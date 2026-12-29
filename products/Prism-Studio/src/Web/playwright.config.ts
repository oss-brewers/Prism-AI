// The browser tier (L10, section 16): the "mock" project runs the journeys against `npm run dev:mock`; with STUDIO_E2E_HOST set, the "host"
// project runs them against the end-to-end host, with the routes it does not serve yet mocked in the page.
import { defineConfig, devices } from '@playwright/test';

const host = process.env.STUDIO_E2E_HOST;

export default defineConfig({
  testDir: './e2e',
  fullyParallel: true,
  // The development server transforms each area's chunk on its first request: a few pages at a time keep it answering.
  workers: process.env.CI ? 2 : 4,
  forbidOnly: !!process.env.CI,
  retries: process.env.CI ? 1 : 0,
  reporter: process.env.CI ? [['list'], ['junit', { outputFile: 'test-results/e2e.xml' }]] : 'list',
  use: { trace: 'retain-on-failure' },
  projects: [
    { name: 'mock', testIgnore: /canvas-scale/, use: { ...devices['Desktop Chrome'], baseURL: 'http://localhost:5174' } },
    // The timed canvas journey runs alone, after the others, against the optimised build (mode "mock"): STU-PERF-1 is about what ships,
    // not React's development build.
    { name: 'perf', testMatch: /canvas-scale/, dependencies: ['mock'], use: { ...devices['Desktop Chrome'], baseURL: 'http://localhost:5175' } },
    ...(host ? [{ name: 'host', use: { ...devices['Desktop Chrome'], baseURL: host } }] : []),
  ],
  webServer: [
    { command: 'npm run dev:mock -- --port 5174 --strictPort', url: 'http://localhost:5174', reuseExistingServer: !process.env.CI, timeout: 120_000 },
    { command: 'npm run build:mock && npm run preview:mock', url: 'http://localhost:5175', reuseExistingServer: !process.env.CI, timeout: 300_000 },
  ],
});
