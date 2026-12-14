import { authenticate, createCategory, createProduct, productListPath, uniqueName } from '../support/catalog';

const list = { method: 'GET', pathname: productListPath };
const rows = 'table tbody tr';

function expectProducts(...names: string[]) {
  cy.get(`${rows} a[href^="/products/"]:not([href$="/edit"])`).should(($links) => {
    expect($links.toArray().map((link) => link.textContent)).to.deep.eq(names);
  });
}

describe('Product listing', () => {
  it('loads real rows, combines search, category and price filters, and handles no results', () => {
    const name = uniqueName('filter');
    authenticate().then((api) => {
      createCategory(api, `${name} A`).then(({ categoryId }) => {
        createProduct(api, categoryId, `${name} Low`, 10);
        createProduct(api, categoryId, `${name} Middle`, 30);
        createProduct(api, categoryId, `${name} High`, 50);
        createProduct(api, categoryId, uniqueName('unrelated'), 30);
        createCategory(api, `${name} B`).then((other) => createProduct(api, other.categoryId, `${name} Other`, 30));
        cy.intercept(list).as('list');
        api.visit('/products');
        cy.wait('@list', { log: false });
        cy.contains('h1', /^Productos$/).should('be.visible');
        cy.get(rows).should('not.be.empty');
        cy.intercept({ ...list, query: { search: name } }).as('search');
        cy.get('#filter-search').type(name);
        cy.wait('@search', { log: false });
        expectProducts(`${name} Low`, `${name} Middle`, `${name} High`, `${name} Other`);

        cy.intercept({ ...list, query: { search: name, categoryId: String(categoryId) } }).as('category');
        cy.get('#filter-category').select(String(categoryId));
        cy.wait('@category', { log: false });
        expectProducts(`${name} Low`, `${name} Middle`, `${name} High`);

        cy.intercept({ ...list, query: { minPrice: '20', maxPrice: '40' } }).as('priceRange');
        cy.get('#filter-min-price').type('20');
        cy.get('#filter-max-price').type('40');
        cy.wait('@priceRange', { log: false });
        expectProducts(`${name} Middle`);

        cy.intercept({ ...list, query: { search: `${name} absent` } }).as('empty');
        cy.get('#filter-search').type(' absent');
        cy.wait('@empty', { log: false });
        cy.contains('Ningún producto coincide con los filtros.').should('be.visible');
        cy.get(rows).should('not.exist');
        cy.contains('button', 'Ver todos los productos').click();
        cy.get(rows).should('not.be.empty');
        cy.get('#filter-search').should('have.value', '');

        cy.go('back');
        cy.get('#filter-search').should('have.value', `${name} absent`);
        cy.get('#filter-category').should('have.value', String(categoryId));
        cy.get('#filter-min-price').should('have.value', '20');
        cy.get('#filter-max-price').should('have.value', '40');
        cy.contains('Ningún producto coincide con los filtros.').should('be.visible');
        cy.go('forward');
        cy.get('#filter-search').should('have.value', '');
        cy.get(rows).should('not.be.empty');
      });
    });
  });

  it('sorts all matching products by price before paginating the two pages', () => {
    const name = uniqueName('paging');
    const ascending = Array.from({ length: 11 }, (_, index) => `${name} ${index + 1}`);
    authenticate().then((api) => {
      createCategory(api, name).then(({ categoryId }) => {
        [...ascending].reverse().forEach((productName, index) => {
          createProduct(api, categoryId, productName, 11 - index);
        });
        api.visit(`/products?categoryId=${categoryId}`);
        cy.get(rows).should('have.length', 11);
        cy.get('#page-size').select('10');
        cy.get(rows).should('have.length', 10);
        cy.intercept({ ...list, query: { sortBy: 'price', sortDirection: 'asc', page: '1', pageSize: '10' } }).as('ascending');
        cy.contains('button', /^Precio/).click();
        cy.wait('@ascending', { log: false });
        cy.contains('th', 'Precio').should('have.attr', 'aria-sort', 'ascending');
        expectProducts(...ascending.slice(0, 10));

        cy.intercept({ ...list, query: { sortBy: 'price', sortDirection: 'asc', page: '2' } }).as('next');
        cy.contains('button', 'Siguiente').click();
        cy.wait('@next', { log: false });
        cy.contains('[aria-current="page"]', 'Página 2 de 2').should('be.visible');
        cy.contains('button', 'Siguiente').should('be.disabled');
        expectProducts(...ascending.slice(10));

        cy.intercept({ ...list, query: { sortBy: 'price', sortDirection: 'desc', page: '1' } }).as('descending');
        cy.contains('button', /^Precio/).click();
        cy.wait('@descending', { log: false });
        cy.contains('th', 'Precio').should('have.attr', 'aria-sort', 'descending');
        expectProducts(...[...ascending].reverse().slice(0, 10));
      });
    });
  });

  it('recovers from a single unavailable product list response (targeted stub)', () => {
    authenticate().then((api) => {
      const name = uniqueName('retry');
      createCategory(api, name).then(({ categoryId }) => {
        createProduct(api, categoryId, name, 10);
        cy.intercept({ ...list, times: 1 }, { statusCode: 503, log: false }).as('unavailable');
        api.visit(`/products?categoryId=${categoryId}`);
        cy.wait('@unavailable', { log: false });
        cy.contains('[role="alert"]', 'Ocurrió un error inesperado').should('be.visible');
        cy.intercept(list).as('recovered');
        cy.contains('[role="alert"] button', 'Reintentar').click();
        cy.wait('@recovered', { log: false }).then(({ response }) => { expect(response?.statusCode).to.eq(200); });
        expectProducts(name);
        cy.get('[role="alert"]').should('not.exist');
      });
    });
  });
});
