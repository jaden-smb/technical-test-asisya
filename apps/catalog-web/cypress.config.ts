import { defineConfig } from 'cypress';

const baseUrl = process.env.CYPRESS_BASE_URL ?? 'http://127.0.0.1:8088';

export default defineConfig({
  viewportWidth: 1280,
  viewportHeight: 900,
  screenshotOnRunFailure: true,
  video: false,
  ...(process.env.CI && {
    reporter: 'junit',
    reporterOptions: { mochaFile: 'cypress/results/e2e-[hash].xml' },
  }),
  e2e: {
    baseUrl,
    specPattern: 'cypress/e2e/**/*.cy.ts',
    testIsolation: true,
    async setupNodeEvents(_on, config) {
      const origin = config.baseUrl;
      const { CATALOG_E2E_STACK_MARKER: marker, CATALOG_E2E_USERNAME: username, CATALOG_E2E_PASSWORD: password } = process.env;
      if (!origin || !/^http:\/\/(127\.0\.0\.1|localhost):[1-9]\d{0,4}$/.test(origin) || !marker || !username || !password) {
        throw new Error('Start a disposable Compose stack and set the Cypress URL, stack marker, and credentials before running Cypress.');
      }
      const response = await fetch(`${origin}/__catalog_e2e_stack`, {
        redirect: 'error', signal: AbortSignal.timeout(5_000),
      }).catch(() => null);
      if (!response?.ok || (await response.text()) !== marker) {
        throw new Error('Disposable Compose stack marker did not match; refusing to run catalog tests.');
      }
      config.env = { ...config.env, username, password };
      return config;
    },
  },
});
