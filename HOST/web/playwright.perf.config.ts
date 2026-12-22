import { defineConfig } from '@playwright/test';
import base from './playwright.config';

export default defineConfig(base, {
  testDir: './perf',
  testMatch: '**/*.perf.ts',
  timeout: 120000,
});
