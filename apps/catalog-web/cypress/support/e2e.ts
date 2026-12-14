beforeEach(() => {
  cy.intercept({ pathname: '/api/**' }, { log: false });
});
