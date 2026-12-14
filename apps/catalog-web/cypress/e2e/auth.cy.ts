import { SESSION_STORAGE_KEY } from '../../src/features/auth/session/tokenStorage';
import { authenticate, credentials, loginPath, productListPath } from '../support/catalog';

function submitLogin(username: string, password: string) {
  cy.get('#username').type(username, { log: false });
  cy.get('#password').type(password, { log: false, parseSpecialCharSequences: false });
  cy.contains('button', 'Ingresar').click();
}

describe('Authentication through Nginx', () => {
  it('redirects unauthenticated deep links and restores the requested route after login', () => {
    cy.intercept({ method: 'POST', pathname: loginPath }).as('login');
    cy.visit('/categories');
    cy.location('pathname').should('eq', '/login');
    credentials().then(({ username, password }) => { submitLogin(username, password); });
    cy.wait('@login', { log: false }).then(({ response }) => {
      expect(response?.statusCode).to.eq(200);
    });
    cy.location('pathname').should('eq', '/categories');
    cy.contains('h1', /^Categorías$/).should('be.visible');
  });

  it('reports invalid credentials from the real API without granting access', () => {
    cy.intercept({ method: 'POST', pathname: loginPath }).as('login');
    cy.visit('/login');
    cy.contains('button', 'Ingresar').click();
    cy.contains('El usuario es obligatorio.').should('be.visible');
    cy.contains('La contraseña es obligatoria.').should('be.visible');
    cy.get('@login.all', { log: false }).should('have.length', 0);

    credentials().then(({ username }) => { submitLogin(username, `invalid-${crypto.randomUUID()}`); });
    cy.wait('@login', { log: false }).then(({ response }) => {
      expect(response?.statusCode).to.eq(401);
    });
    cy.contains('[role="alert"]', 'Usuario o contraseña incorrectos.').should('be.visible');
    cy.location('pathname').should('eq', '/login');
  });

  it('keeps the real JWT across reload, sends it as Bearer auth and removes it on logout', () => {
    cy.intercept({ method: 'GET', pathname: productListPath }).as('products');
    cy.visit('/login');
    credentials().then(({ username, password }) => { submitLogin(username, password); });
    cy.wait('@products', { log: false }).then(({ request, response }) => {
      const authorization = request.headers.authorization;
      expect(typeof authorization === 'string' && /^Bearer [\w-]+\.[\w-]+\.[\w-]+$/.test(authorization), 'Bearer JWT sent').to.eq(true);
      expect(response?.statusCode).to.eq(200);
      cy.reload();
      cy.wait('@products', { log: false }).then(({ request: afterReload, response: reloaded }) => {
        expect(afterReload.headers.authorization === authorization, 'same JWT after reload').to.eq(true);
        expect(reloaded?.statusCode).to.eq(200);
      });
    });
    cy.contains('h1', /^Productos$/).should('be.visible');
    cy.contains('button', 'Cerrar sesión').click();
    cy.location('pathname').should('eq', '/login');
    cy.window({ log: false }).then((win) => {
      expect(win.localStorage.getItem(SESSION_STORAGE_KEY) === null, 'session cleared').to.eq(true);
    });
    cy.visit('/products');
    cy.location('pathname').should('eq', '/login');
  });

  it('clears the session and redirects when a protected request receives a 401 (targeted stub)', () => {
    authenticate().then((api) => {
      cy.intercept({ method: 'GET', pathname: productListPath, times: 1 }, { statusCode: 401, log: false }).as('rejected');
      api.visit('/products');
    });
    cy.wait('@rejected', { log: false });
    cy.location('pathname').should('eq', '/login');
    cy.contains('[role="status"]', 'Tu sesión expiró. Inicia sesión nuevamente.').should('be.visible');
    cy.window({ log: false }).then((win) => {
      expect(win.localStorage.getItem(SESSION_STORAGE_KEY) === null, 'rejected session cleared').to.eq(true);
    });
  });
});
