import type { BulkGenerationJob, GenerateProductsRequest, GenerateProductsResult } from '../../src/features/bulk-generation/types/bulkGenerationTypes';
import type { ProductListItem } from '../../src/features/products/types/productTypes';
import type { PagedResult } from '../../src/shared/types/pagination';
import { authenticate, createCategory, uniqueName } from '../support/catalog';

const jobsPath = '/api/Products/bulk-jobs';
const count = 3;
const seed = 321;

it('validates and completes a small generation in the default immediate mode', () => {
  const name = uniqueName('immediate');
  authenticate().then((api) => {
    createCategory(api, name).then(({ categoryId }) => {
      cy.intercept({ method: 'POST', pathname: /^\/api\/Product\/?$/ }).as('generate');
      api.visit('/products/generate');
      cy.get('#count').clear();
      cy.get('#count').type('100001');
      cy.get('#seed').type('1.5');
      cy.contains('button', /^Generar productos$/).click();
      cy.contains(/^Máximo .* productos por solicitud\.$/).should('be.visible');
      cy.contains('Selecciona al menos una categoría.').should('be.visible');
      cy.contains('Debe ser un número entero.').should('be.visible');
      cy.get('@generate.all', { log: false }).should('have.length', 0);

      cy.get('#count').clear();
      cy.get('#count').type(String(count));
      cy.get('#seed').clear();
      cy.get('#seed').type('0');
      cy.contains('label', name).find('input[type="checkbox"]').check();
      cy.contains('button', /^Generar productos$/).click();
      cy.wait<GenerateProductsRequest, GenerateProductsResult>('@generate', { log: false }).then(({ request, response }) => {
        expect(request.body).to.deep.eq({ count, seed: 0, categoryIds: [categoryId] });
        expect(response?.statusCode).to.eq(201);
        expect(response?.body.insertedCount).to.eq(count);
      });
      cy.contains('[role="status"]', `Se insertaron ${count} productos`).should('contain.text', '(semilla 0)');
      cy.contains('a', /^Ver productos$/).should('have.attr', 'href', '/products');
    });
  });
});

it('reuses the job key after a lost response and sends a new key for changed input', () => {
  const name = uniqueName('job retry');
  authenticate().then((api) => {
    createCategory(api, name).then(({ categoryId }) => {
      cy.intercept('POST', jobsPath).as('accepted');
      cy.intercept({ method: 'POST', pathname: jobsPath, times: 2 }, { forceNetworkError: true }).as('lost');
      api.visit('/products/generate');
      cy.get('#count').clear();
      cy.get('#count').type(String(count));
      cy.contains('label', name).find('input[type="checkbox"]').check();
      cy.contains('label', 'En segundo plano').find('input[type="radio"]').check();
      const submit = () => cy.contains('button', /^Generar en segundo plano$/).click();
      const payload = { count, seed: null, categoryIds: [categoryId] };

      submit();
      cy.wait<GenerateProductsRequest>('@lost', { log: false }).then(({ request: first }) => {
        const key = first.headers['idempotency-key'];
        expect(key).to.be.a('string').with.length.greaterThan(0);
        expect(first.body).to.deep.eq(payload);
        cy.contains('[role="alert"]', 'No se pudo conectar con el servidor.').should('be.visible');
        submit();
        cy.wait<GenerateProductsRequest>('@lost', { log: false }).then(({ request: retry }) => {
          expect(retry.headers['idempotency-key']).to.eq(key);
          expect(retry.body).to.deep.eq(payload);
        });
        cy.contains('[role="alert"]', 'No se pudo conectar con el servidor.').should('be.visible');

        cy.get('#count').clear();
        cy.get('#count').type(String(count + 1));
        submit();
        cy.wait<GenerateProductsRequest, BulkGenerationJob>('@accepted', { log: false }).then(({ request, response }) => {
          expect(request.headers['idempotency-key']).to.be.a('string').and.not.eq(key);
          expect(request.body).to.deep.eq({ ...payload, count: count + 1 });
          expect(response?.statusCode).to.eq(202);
        });
      });
      cy.contains('[role="status"]', 'Solicitud aceptada.').should('be.visible');
    });
  });
});

it('accepts a small background job, observes completion and finds its products and history entry', () => {
  const name = uniqueName('bulk');
  authenticate().then((api) => {
    createCategory(api, name).then(({ categoryId }) => {
      cy.intercept('POST', jobsPath).as('submitJob');
      cy.intercept({ method: 'GET', pathname: /^\/api\/Products\/bulk-jobs\/[^/]+$/ }).as('jobStatus');
      cy.intercept({ method: 'GET', pathname: jobsPath }).as('history');
      api.visit('/products/generate');
      cy.get('#count').clear();
      cy.get('#count').type(String(count));
      cy.get('#seed').type(String(seed));
      cy.contains('label', name).find('input[type="checkbox"]').check();
      cy.contains('label', 'En segundo plano').find('input[type="radio"]').check();
      cy.contains('button', /^Generar en segundo plano$/).click();
      cy.wait<GenerateProductsRequest, BulkGenerationJob>('@submitJob', { log: false }).then(({ request, response }) => {
        expect(request.body).to.deep.eq({ count, seed, categoryIds: [categoryId] });
        expect(request.headers['idempotency-key']).to.be.a('string').with.length.greaterThan(0);
        expect(response?.statusCode).to.eq(202);
        if (!response) throw new Error('No job acceptance response');
        const { jobId, status } = response.body;
        expect(status, 'initial job state').to.eq('Pending');
        expect(response.headers.location).to.include(`${jobsPath}/${jobId}`);
        const detailsPath = `/products/generate/jobs/${jobId}`;
        cy.location('pathname').should('eq', detailsPath);
        cy.contains('[role="status"]', 'Solicitud aceptada.').should('be.visible');
        cy.wait<unknown, BulkGenerationJob>('@jobStatus', { log: false }).then(({ response: snapshot }) => {
          expect(snapshot?.statusCode).to.eq(200);
          expect(snapshot?.body.jobId).to.eq(jobId);
          expect(snapshot?.body.requestedCount).to.eq(count);
        });
        cy.contains('dd', /^Completado$/, { timeout: 60_000 }).should('be.visible');
        cy.contains('[role="status"]', `Se insertaron ${count} productos`).should('be.visible');
        api.request<PagedResult<ProductListItem>>('GET', `/Products?categoryId=${categoryId}`).then(({ status: listed, body }) => {
          expect(listed).to.eq(200);
          expect(body.totalCount).to.eq(count);
          expect(body.items.map((product) => product.categoryId)).to.deep.eq([categoryId, categoryId, categoryId]);
        });
        cy.contains('a', /^Historial de trabajos$/).click();
        cy.wait('@history', { log: false });
        cy.contains('h1', /^Historial de trabajos$/).should('be.visible');
        cy.get(`a[href="${detailsPath}"]`).closest('tr').within(() => {
          cy.contains('td', /^Completado$/).should('be.visible');
          cy.get('td[data-label="Insertados"]').should('have.text', String(count));
        });
      });
    });
  });
});
