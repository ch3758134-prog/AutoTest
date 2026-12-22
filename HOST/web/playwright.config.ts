import { defineConfig } from '@playwright/test';
export default defineConfig({
  testDir:'./tests', fullyParallel:false, workers:1, retries:0, reporter:'list',
  use:{headless:true,screenshot:'off',video:'off',trace:'off',serviceWorkers:'block',
    locale:'zh-CN',timezoneId:'Asia/Shanghai',viewport:{width:1280,height:720},browserName:'chromium',
    ...(process.env.AUTOTEST_HEADLESS_CHROMIUM ? {launchOptions:{executablePath:process.env.AUTOTEST_HEADLESS_CHROMIUM}} : {})}
});
