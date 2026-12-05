const { defineConfig } = require('@playwright/test');
module.exports = defineConfig({ testDir: '.', testMatch: 'screen-navigation.bench.js', workers: 1,
  use: { browserName: 'chromium', viewport: { width: 1280, height: 720 } } });
