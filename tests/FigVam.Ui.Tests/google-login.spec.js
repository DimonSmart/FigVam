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
  await page.route('**/api/auth/account', route => route.fulfill({json:{email:'test@example.com',emailConfirmed:true,googleLinked:true,googleEnabled:true,passwordEnabled:true,csrfToken:'controlled-test-csrf'}}));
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
  await page.route('**/api/auth/account', route => route.fulfill({json:{email:account?.email??'',emailConfirmed:true,googleLinked:true,googleEnabled:true,passwordEnabled:true,csrfToken:'test-csrf'}}));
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

test('Google-only user can add a password and request confirmed email change from profile',async({page})=>{
  const account={email:'member@example.com',emailConfirmed:true,hasPassword:false,googleLinked:true,
    googleEnabled:true,passwordEnabled:true,emailDeliveryEnabled:true,canUnlinkGoogle:false,canRemovePassword:false,csrfToken:'test-csrf'};
  const posts=[];
  await page.route('**/api/auth/config',route=>route.fulfill({json:{mode:'google',...account}}));
  await page.route('**/api/auth/session',route=>route.fulfill({json:{authenticated:true,csrfToken:'test-csrf',actorId:'member',email:account.email,admin:false}}));
  await page.route('**/api/v1/documents?*',route=>route.fulfill({json:{items:[],nextCursor:null}}));
  await page.route('**/api/users/me',route=>route.fulfill({json:{email:account.email,name:'Member',about:null}}));
  await page.route('**/api/auth/account',route=>route.fulfill({json:account}));
  await page.route('**/api/auth/change-password',route=>{
    posts.push({body:route.request().postDataJSON(),csrf:route.request().headers()['x-csrf-token']});
    account.hasPassword=true;account.canUnlinkGoogle=true;account.canRemovePassword=true;
    return route.fulfill({json:{changed:true}});
  });
  await page.route('**/api/auth/request-email-change',route=>{
    posts.push({body:route.request().postDataJSON(),csrf:route.request().headers()['x-csrf-token']});
    return route.fulfill({json:{requested:true}});
  });
  await page.goto('/');
  await page.locator('#home-profile').click();
  const login=page.getByRole('region',{name:'Способы входа'});
  await expect(login.getByText('Локальный пароль не настроен')).toBeVisible();
  await expect(login.locator('#account-current-password')).toHaveCount(0);
  await expect(login.getByRole('button',{name:'Отключить Google'})).toHaveCount(0);
  await expect(login.locator('input[type=password]')).toHaveCount(0);
  await login.getByRole('button',{name:'Установить пароль'}).click();
  await login.locator('#account-new-password').fill('TestPass123!');
  await login.locator('#account-confirm-password').fill('TestPass123!');
  await login.getByRole('button',{name:'Сохранить пароль'}).click();
  await expect(login.getByText('Локальный пароль настроен',{exact:true})).toBeVisible();
  await expect(login.locator('input[type=password]')).toHaveCount(0);
  await login.getByRole('button',{name:'Сменить пароль'}).click();
  await login.locator('#account-current-password').fill('DiscardedSecret');
  await login.getByRole('button',{name:'Удалить пароль'}).click();
  await expect(login.locator('input[type=password]')).toHaveCount(1);
  await login.getByRole('button',{name:'Сменить пароль'}).click();
  await expect(login.locator('#account-current-password')).toHaveValue('');
  await login.getByRole('button',{name:'Изменить email'}).click();
  expect(posts[0]).toEqual({body:{currentPassword:null,newPassword:'TestPass123!'},csrf:'test-csrf'});
  await login.locator('#account-new-email').fill('new@example.com');
  await login.getByRole('button',{name:'Отправить подтверждение'}).click();
  await expect(login.getByRole('status')).toContainText('После подтверждения');
  await expect(page.locator('#profile-email')).toHaveValue(account.email);
  expect(posts[1]).toEqual({body:{newEmail:'new@example.com'},csrf:'test-csrf'});
});

test('password recovery and invitation forms send secrets only in CSRF posts',async({page})=>{
  const invitation='abcdefghijklmnopqrstuvwxyz0123456789_-ABCDE';
  const posts=[];
  await page.route('**/api/auth/config',r=>r.fulfill({json:{mode:'google',googleEnabled:true,passwordEnabled:true,emailDeliveryEnabled:true}}));
  await page.route('**/api/auth/session',r=>r.fulfill({json:{authenticated:false,csrfToken:'test-csrf'}}));
  for(const endpoint of ['register-password','request-password-reset','reset-password'])
    await page.route('**/api/auth/'+endpoint,r=>{
      posts.push({endpoint,body:r.request().postDataJSON(),csrf:r.request().headers()['x-csrf-token']});
      return r.fulfill({json:{registered:true,confirmationSent:true,requested:true,changed:true}});
    });
  await page.goto('/#invite='+invitation);
  await expect(page.locator('#register-password-form')).toBeVisible();
  expect(new URL(page.url()).hash).toBe('');
  await page.locator('#register-name').fill('Invitee');
  await page.locator('#register-email').fill('user@example.com');
  await page.locator('#register-password').fill('TestPass123!');
  await page.getByRole('button',{name:'Зарегистрироваться по email'}).click();
  await expect(page.getByText('Проверьте почту и подтвердите email перед входом.')).toBeVisible();
  expect(posts[0]).toEqual({endpoint:'register-password',body:{code:invitation,email:'user@example.com',name:'Invitee',password:'TestPass123!'},csrf:'test-csrf'});
  await page.getByRole('button',{name:'Забыли пароль?'}).click();
  await page.locator('#reset-email').fill('user@example.com');
  await page.locator('#forgot-password-form').getByRole('button',{name:'Отправить письмо'}).click();
  await expect(page.locator('#forgot-password-form [role=status]')).toContainText('письмо восстановления');
  expect(posts[1]).toEqual({endpoint:'request-password-reset',body:{email:'user@example.com'},csrf:'test-csrf'});
  await page.goto('about:blank');
  await page.goto('/#resetUser=actor&resetToken=opaque%2Btest');
  await expect(page.locator('#reset-password-form')).toBeVisible();
  expect(new URL(page.url()).hash).toBe('');
  await expect(page.locator('#local-login-form')).toBeHidden();
  await page.locator('#reset-new-password').fill('RecoveryPass123!');
  await page.locator('#reset-repeat-password').fill('RecoveryPass123!');
  await page.getByRole('button',{name:'Сохранить пароль'}).click();
  await expect(page.getByText('Пароль сохранён. Теперь можно войти по email и паролю.')).toBeVisible();
  expect(posts[2]).toEqual({endpoint:'reset-password',body:{userId:'actor',token:'opaque+test',newPassword:'RecoveryPass123!'},csrf:'test-csrf'});
});
