// Browser tests of the page. By default a small file server (server.js) serves static/. With XPA_EXE set to a built
// XProtectAssistant.exe, the same tests run on the page as the real app serves it. The API is always pretend (fake-api.js).
const { defineConfig } = require('@playwright/test');

const exe = process.env.XPA_EXE;
const url = exe ? 'http://127.0.0.1:8765' : 'http://127.0.0.1:8799';

module.exports = defineConfig({
  testDir: '.',
  timeout: 20000,
  expect: { timeout: 5000 },
  fullyParallel: true,
  forbidOnly: !!process.env.CI,
  reporter: 'list',
  use: {
    baseURL: url,
    locale: 'en-AU',
    // XPA_BROWSER=msedge or chrome uses the installed browser instead of Playwright's own
    channel: process.env.XPA_BROWSER || undefined,
    trace: 'retain-on-failure',
  },
  webServer: {
    command: exe ? `"${exe}" --no-browser --console` : 'node server.js',
    env: { PORT: '8765' },
    url,
    reuseExistingServer: false,
    timeout: 60000,
  },
});
