const { openCreateDocument } = require('./home-dialogs');
const { test, expect, bearer } = require('./fixtures');
const { show }=require('./ui-panels');

test('Google mode shows sign-in without a bearer input', async ({ page }) => {
  await page.route('**/api/auth/config', route => route.fulfill({ json: { mode: 'google' } }));
  await page.route('**/api/auth/session', route => route.fulfill({ json: { authenticated: false } }));
  await page.goto('/');
  await expect(page.locator('#google-login')).toBeVisible();
  await expect(page.locator('#authentication-form')).toBeHidden();
  await expect(page.locator('#token')).toBeHidden();
  await expect(page.locator('#google-login')).toHaveAttribute('href', '/api/auth/login');
});

test('developer authentication prefills the ordinary local login form', async ({ page }) => {
  await page.route('**/api/auth/config', route => route.fulfill({ json: {
    mode: 'google', googleEnabled: false, passwordEnabled: true, developerAuthentication: true,
    developerUserName: 'test user', developerUserPassword: 'TestPassword123!'
  } }));
  await page.route('**/api/auth/session', route => route.fulfill({ json: { authenticated: false } }));
  await page.goto('/');
  await expect(page.locator('#local-login-form')).toBeVisible();
  await expect(page.locator('#login-name')).toHaveValue('test user');
  await expect(page.locator('#login-password')).toHaveValue('TestPassword123!');
  await expect(page.locator('#development-login-form')).toHaveCount(0);
});

test('Google cookie session restores workspace and logout sends CSRF header', async ({ page }) => {
  let logoutCsrf = null;
  await page.route('**/api/auth/config', route => route.fulfill({ json: { mode: 'google' } }));
  await page.route('**/api/auth/session', route => route.fulfill({ json: {
    authenticated: true, csrfToken: 'controlled-test-csrf', actorId: 'google:test', email: 'test@example.com', admin: false
  } }));
  await page.route('**/api/v1/documents?*', route => route.fulfill({ json: { items: [], nextCursor: null } }));
  await page.route('**/api/users/me', route => route.fulfill({ json: { email:'test@example.com', name:'Test User', about:null } }));
  await page.route('**/api/auth/logout', route => {
    logoutCsrf = route.request().headers()['x-csrf-token'];
    return route.fulfill({ json: { signedOut: true } });
  });
  await page.goto('/');
  await expect(page.locator('#authentication')).toBeHidden();
  await expect(page.locator('#documents-view')).toBeVisible();
  await page.locator('#home-profile').click();
  await page.locator('#profile-signout').click();
  await expect(page.locator('#google-login')).toBeVisible();
  expect(logoutCsrf).toBe('controlled-test-csrf');
});

// Use the loopback test server for document operations, simulating only the Google session.
test('profile shows the current Google identity, fits long email and retains signout', async ({ page }) => {
  const firstEmail = `${'a'.repeat(64)}@${'b'.repeat(63)}.example.com`;
  let account = { email: firstEmail, name: 'First User' };
  await page.setExtraHTTPHeaders({ Authorization: `Bearer ${bearer}` });
  await page.route('**/api/auth/config', route => route.fulfill({ json: { mode: 'google' } }));
  await page.route('**/api/auth/session', route => route.fulfill({ json: account
    ? { authenticated: true, csrfToken: 'test-csrf', actorId: account.email, admin: false, ...account }
    : { authenticated: false } }));
  await page.route('**/api/auth/logout', route => { account = null; return route.fulfill({ json: { signedOut: true } }); });
  await page.route('**/api/users/me', route => route.fulfill({ json: account }));
  await page.goto('/');
  await openCreateDocument(page); await page.getByLabel('Имя нового документа').fill('Account menu test');
  await page.getByRole('button', { name: 'Создать документ', exact: true }).click();
  await expect(page.locator('#editor-view')).toBeVisible();
  const editorUrl = page.url();
  const menu=page.locator('#home-profile-content');
  await show(page,'account');
  const identity = menu.locator('.account-profile-form');
  const signout = menu.getByRole('button', { name: 'Выйти из аккаунта', exact: true });
  await expect(identity.locator('#profile-name')).toHaveValue('First User');
  await expect(identity.locator('#profile-email')).toHaveValue(firstEmail);
  await expect(signout).toBeVisible();
  expect(await identity.evaluate(el => el.scrollWidth <= el.clientWidth)).toBe(true);
  expect((await identity.boundingBox()).y + (await identity.boundingBox()).height).toBeLessThanOrEqual((await signout.boundingBox()).y);
  await signout.click();
  await expect(page.locator('#google-login')).toBeVisible();
  await expect(identity).toHaveCount(0);
  account = { email: 'second@example.com', name: null };
  await page.goto(editorUrl);
  await expect(page.locator('#editor-view')).toBeVisible();
  await show(page,'account');
  await expect(identity.locator('#profile-email')).toHaveValue('second@example.com');
  await expect(identity.locator('#profile-name')).toHaveValue('');
  await expect(signout).toBeVisible();
});
