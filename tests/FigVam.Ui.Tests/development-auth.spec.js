const { test, expect } = require('./fixtures');

// This spec exercises the real Development-mode server (no /api/auth/config mock).
// Run it with: FIGVAM_TEST_AUTH_MODE=Development npx playwright test development-auth.spec.js
const development = process.env.FIGVAM_TEST_AUTH_MODE === 'Development';
test.describe('Development simulation', () => {
  test.skip(!development, 'Set FIGVAM_TEST_AUTH_MODE=Development to start the server in Development mode.');

  test('enters the workspace automatically as TestUser without asking for a name', async ({ page }) => {
    await page.goto('/');
    await expect(page.locator('#authentication')).toBeHidden();
    await expect(page.locator('#documents-view')).toBeVisible();
    // No token input and no name prompt: the simulated session starts immediately.
    await expect(page.locator('#authentication-form')).toBeHidden();
    await expect(page.locator('#token')).toBeHidden();
    // The home header carries the simulation-aware signout label.
    await expect(page.locator('#disconnect')).toHaveText('Завершить симуляцию');
  });

  test('the simulated user is an equal administrator in the user list', async ({ page }) => {
    await page.goto('/');
    await expect(page.locator('#home-users')).toBeVisible();
    await page.getByRole('button', { name: 'Пользователи' }).click();
    await expect(page.locator('#user-admin')).toBeVisible();
    const row = page.locator('#user-admin-list li');
    await expect(row).toHaveCount(1);
    await expect(row.locator('.user-row-label strong')).toHaveText('TestUser');
    await expect(row.locator('.user-row-binding')).toHaveText('Симуляция');
  });

  test('the editor authenticates API calls automatically and shows the simulated identity', async ({ page }) => {
    let authenticatedCalls = 0;
    page.on('request', request => {
      if (request.url().includes('/api/') && request.headers()['authorization']?.startsWith('Bearer '))
        authenticatedCalls += 1;
    });
    await page.goto('/');
    await expect(page.locator('#documents-view')).toBeVisible();
    await page.getByLabel('Имя нового документа').fill('Development run');
    await page.getByRole('button', { name: 'Создать документ' }).click();
    await expect(page.locator('#editor-view')).toBeVisible();
    expect(authenticatedCalls).toBeGreaterThan(0);
    // The editor account menu carries the simulated identity.
    const identity = page.locator('.account-menu .account-identity');
    await page.locator('.account-menu summary').click();
    await expect(identity).toContainText('TestUser');
    await expect(identity).toContainText('testuser@gmail.com');
  });
});
