import type { ProductDetails, SaveProductRequest } from '../../src/features/products/types/productTypes';
import { authenticate, createCategory, createProduct, productListPath, uniqueName } from '../support/catalog';

function setPrice(price: string) {
  cy.get('#unitPrice').clear();
  cy.get('#unitPrice').type(price);
}

describe('Product CRUD', () => {
  it('rejects invalid values, creates a product and renders its actual category image on the details page', () => {
    const productName = uniqueName('create');
    const categoryName = uniqueName('pictured');
    authenticate().then((api) => {
      cy.fixture<{ base64: string }>('category-picture.json').then(({ base64 }) => {
        createCategory(api, categoryName, base64).then(({ categoryId }) => {
          cy.intercept({ method: 'POST', pathname: productListPath }).as('create');
          cy.intercept('GET', `/api/Categories/${categoryId}/picture`).as('categoryPicture');
          api.visit('/products/new');
          setPrice('-1');
          cy.contains('button', /^Crear producto$/).click();
          cy.contains('El nombre es obligatorio.').should('be.visible');
          cy.contains('Selecciona una categoría.').should('be.visible');
          cy.contains('El precio no puede ser negativo.').should('be.visible');
          cy.get('@create.all', { log: false }).should('have.length', 0);

          cy.get('#productName').type(productName);
          cy.get('#categoryId').select(categoryName);
          setPrice('24.501');
          cy.contains('button', /^Crear producto$/).click();
          cy.contains('Máximo 2 decimales.').should('be.visible');
          cy.get('@create.all', { log: false }).should('have.length', 0);

          setPrice('24.50');
          cy.contains('button', /^Crear producto$/).click();
          cy.wait<SaveProductRequest, ProductDetails>('@create', { log: false }).then(({ request, response }) => {
            expect(request.body).to.include({ productName, categoryId, unitPrice: 24.5 });
            expect(response?.statusCode).to.eq(201);
            cy.location('pathname').should('eq', `/products/${response?.body.productId ?? 0}`);
          });
          cy.contains('h1', productName).should('be.visible');
          const image = `img[alt="Imagen de la categoría ${categoryName}"]`;
          cy.get(image).scrollIntoView();
          cy.wait('@categoryPicture', { log: false }).then(({ response }) => {
            expect(response?.statusCode).to.eq(200);
            expect(response?.headers['content-type']).to.include('image/png');
          });
          cy.get<HTMLImageElement>(image).should(($img) => {
            expect($img[0]?.naturalWidth, 'decoded category picture').to.eq(1);
          });
        });
      });
    });
  });

  it('opens a product from the list and edits using the strong ETag from the edit form GET', () => {
    const originalName = uniqueName('edit');
    const updatedName = `${originalName} updated`;
    authenticate().then((api) => {
      createCategory(api, originalName).then(({ categoryId }) => {
        createProduct(api, categoryId, originalName, 42).then(({ productId }) => {
          const path = `/Products/${productId}`;
          api.visit(`/products?categoryId=${categoryId}`);
          cy.contains('table a', originalName).click();
          cy.location('pathname').should('eq', `/products/${productId}`);
          cy.contains('h1', originalName).should('be.visible');
          cy.intercept('GET', `/api${path}`).as('loadEdit');
          cy.intercept('PUT', `/api${path}`).as('update');
          cy.contains('a', /^Editar$/).click();
          cy.wait('@loadEdit', { log: false }).then(({ response }) => {
            const etag = response?.headers.etag;
            expect(etag).to.match(/^".+"$/);
            cy.get('#productName').should('have.value', originalName).clear();
            cy.get('#productName').type(updatedName);
            setPrice('57.25');
            cy.contains('button', 'Guardar cambios').click();
            cy.wait<SaveProductRequest, ProductDetails>('@update', { log: false }).then(({ request, response: saved }) => {
              expect(request.headers['if-match']).to.eq(etag);
              expect(request.body).to.include({ productName: updatedName, unitPrice: 57.25 });
              expect(saved?.statusCode).to.eq(200);
            });
          });
          cy.contains('h1', updatedName).should('be.visible');
          cy.reload();
          cy.contains('h1', updatedName).should('be.visible');
          api.request<ProductDetails>('GET', path).then(({ status, body }) => {
            expect(status).to.eq(200);
            expect(body).to.include({ productName: updatedName, unitPrice: 57.25 });
          });
        });
      });
    });
  });

  it('preserves unsaved changes when another writer updates the product first', () => {
    const name = uniqueName('edit conflict');
    authenticate().then((api) => {
      createCategory(api, name).then(({ categoryId }) => {
        createProduct(api, categoryId, name, 42).then(({ productId }) => {
          const path = `/Products/${productId}`;
          const editPath = `/products/${productId}/edit`;
          cy.intercept('GET', `/api${path}`).as('loadEdit');
          cy.intercept('PUT', `/api${path}`).as('update');
          api.visit(editPath);
          cy.wait<unknown, ProductDetails>('@loadEdit', { log: false }).then(({ request, response }) => {
            const authorization = request.headers.authorization;
            const etag = response?.headers.etag;
            if (!response || typeof authorization !== 'string' || typeof etag !== 'string') {
              throw new Error('Expected an authenticated edit request and a product ETag.');
            }
            const { quantityPerUnit, unitPrice, unitsInStock, unitsOnOrder, reorderLevel, discontinued } = response.body;
            const otherEdit: SaveProductRequest = {
              productName: `${name} updated elsewhere`, categoryId, quantityPerUnit, unitPrice,
              unitsInStock, unitsOnOrder, reorderLevel, discontinued,
            };
            cy.request({
              method: 'PUT', url: `/api${path}`, body: otherEdit,
              headers: { Authorization: authorization, 'If-Match': etag }, log: false,
            }).its('status').should('eq', 200);
          });

          cy.get('#productName').should('have.value', name).clear();
          cy.get('#productName').type(`${name} unsaved`);
          cy.contains('button', 'Guardar cambios').click();
          cy.wait('@update', { log: false }).its('response.statusCode').should('eq', 412);
          cy.contains('[role="alert"]', 'Otro usuario modificó el producto.').should('be.visible');
          cy.location('pathname').should('eq', editPath);
          cy.get('#productName').should('have.value', `${name} unsaved`);
          api.request<ProductDetails>('GET', path).its('body.productName').should('eq', `${name} updated elsewhere`);
        });
      });
    });
  });

  it('deletes only after confirmation and verifies the record is absent in the API', () => {
    const name = uniqueName('delete');
    authenticate().then((api) => {
      createCategory(api, name).then(({ categoryId }) => {
        createProduct(api, categoryId, name, 19).then(({ productId }) => {
          const path = `/Products/${productId}`;
          cy.intercept('DELETE', `/api${path}`).as('delete');
          api.visit(`/products?categoryId=${categoryId}`);
          cy.get(`button[aria-label="Eliminar ${name}"]`).click();
          cy.contains('dialog', name).should('be.visible');
          cy.contains('dialog button', /^Cancelar$/).click();
          cy.get('dialog[open]').should('not.exist');
          cy.contains('table a', name).should('be.visible');
          cy.get('@delete.all', { log: false }).should('have.length', 0);

          cy.get(`button[aria-label="Eliminar ${name}"]`).click();
          cy.contains('dialog button', /^Eliminar$/).click();
          cy.wait('@delete', { log: false }).then(({ response }) => { expect(response?.statusCode).to.eq(204); });
          cy.contains('[role="status"]', `Producto "${name}" eliminado.`).should('be.visible');
          cy.contains('table a', name).should('not.exist');
          api.request('GET', path).then(({ status }) => { expect(status).to.eq(404); });
        });
      });
    });
  });
});

describe('Categories', () => {
  it('validates the required name, creates a pictured category and offers it on the product form', () => {
    const categoryName = uniqueName('category');
    authenticate().then((api) => {
      cy.intercept({ method: 'POST', pathname: /^\/api\/Category\/?$/ }).as('category');
      api.visit('/categories');
      cy.contains('button', 'Crear categoría').click();
      cy.contains('El nombre es obligatorio.').should('be.visible');
      cy.get('@category.all', { log: false }).should('have.length', 0);

      cy.get('#categoryName').type(categoryName);
      cy.get('#description').type('Category created in Cypress');
      cy.fixture<{ base64: string }>('category-picture.json').then(({ base64 }) => {
        cy.get('#picture').selectFile({ contents: Cypress.Buffer.from(base64, 'base64'), fileName: 'category.png', mimeType: 'image/png' });
        cy.contains('button', 'Crear categoría').click();
        cy.wait<{ picture: string }>('@category', { log: false }).then(({ request, response }) => {
          expect(request.body.picture).to.eq(base64);
          expect(response?.statusCode).to.eq(201);
        });
      });
      cy.contains('[role="status"]', `Categoría "${categoryName}" creada.`).should('be.visible');
      cy.contains('li', categoryName).should('be.visible').find<HTMLImageElement>('img').scrollIntoView();
      cy.get<HTMLImageElement>(`img[alt="Imagen de la categoría ${categoryName}"]`).should(($img) => {
        expect($img[0]?.naturalWidth, 'decoded uploaded picture').to.eq(1);
      });
      cy.visit('/products/new');
      cy.get('#categoryId').select(categoryName);
      cy.get('#categoryId option:checked').should('have.text', categoryName);
    });
  });
});
