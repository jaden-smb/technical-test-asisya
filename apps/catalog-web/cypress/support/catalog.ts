import type { LoginResponse } from '../../src/features/auth/authTypes';
import { SESSION_STORAGE_KEY } from '../../src/features/auth/session/tokenStorage';
import type { Category } from '../../src/features/categories/categoryTypes';
import type { ProductDetails, SaveProductRequest } from '../../src/features/products/types/productTypes';

export const productListPath = /^\/api\/Products\/?$/;
export const loginPath = /^\/api\/Auth\/Login\/?$/;

export function credentials() {
  return cy.env(['username', 'password'], { log: false }).then(({ username, password }) => {
    if (typeof username !== 'string' || typeof password !== 'string') {
      throw new Error('Disposable stack credentials were not configured.');
    }
    return { username, password };
  });
}

interface CatalogApi {
  request<T>(method: string, path: string, body?: Cypress.RequestBody): Cypress.Chainable<Cypress.Response<T>>;
  visit(path: string): Cypress.Chainable<Cypress.AUTWindow>;
}

export function authenticate(): Cypress.Chainable<CatalogApi> {
  return credentials().then(({ username, password }) =>
    cy.request<LoginResponse>({
      method: 'POST', url: '/api/Auth/Login', body: { username, password }, log: false, failOnStatusCode: false,
    }).then(({ status, body: { accessToken, expiresAt } }) => {
      expect(status, 'disposable user login status').to.eq(200);
      return {
        request<T>(method: string, path: string, body?: Cypress.RequestBody) {
          return cy.request<T>({
            method, url: `/api${path}`, body, headers: { Authorization: `Bearer ${accessToken}` },
            log: false, failOnStatusCode: false, retryOnNetworkFailure: false,
          });
        },
        visit(path: string) {
          return cy.visit(path, {
            onBeforeLoad(win) {
              win.localStorage.setItem(SESSION_STORAGE_KEY, JSON.stringify({ username, accessToken, expiresAt }));
            },
          });
        },
      };
    }),
  );
}

export function uniqueName(label: string): string {
  return `E2E ${label} ${crypto.randomUUID().slice(0, 12)}`;
}

export function createCategory(api: CatalogApi, categoryName: string, picture?: string) {
  return api.request<Category>('POST', '/Category', { categoryName, picture }).then(({ status, body }) => {
    expect(status, 'category seed status').to.eq(201);
    return body;
  });
}

export function createProduct(api: CatalogApi, categoryId: number, productName: string, unitPrice: number) {
  const body: SaveProductRequest = {
    categoryId, productName, unitPrice, unitsInStock: 5, unitsOnOrder: 0, reorderLevel: 0,
    quantityPerUnit: null, discontinued: false,
  };
  return api.request<ProductDetails>('POST', '/Products', body).then(({ status, body: product }) => {
    expect(status, 'product seed status').to.eq(201);
    return product;
  });
}
