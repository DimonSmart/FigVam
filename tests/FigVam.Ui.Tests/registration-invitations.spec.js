const {test,expect}=require('./fixtures');

test('administrator creates and displays a scannable invitation on a phone; invitee starts registration',async({page},testInfo)=>{
  await page.setViewportSize({width:390,height:844});
  const code='Abcdefghijklmnopqrstuvwxyz0123456789_-ABCDE';
  const invitation={id:'invite-id',createdUtc:'2026-12-24T00:00:00Z',expiresUtc:'2026-12-31T00:00:00Z',email:null,status:'active',usedBy:null};
  let admin=true,items=[],posted,prepared,revoked=false;
  await page.route('**/api/auth/config',route=>route.fulfill({json:{mode:'google',googleEnabled:true,passwordEnabled:false}}));
  await page.route('**/api/auth/session',route=>route.fulfill({json:admin?{authenticated:true,csrfToken:'test-csrf',actorId:'admin',email:'admin@example.invalid',admin:true}:{authenticated:false,csrfToken:'anon-csrf'}}));
  await page.route('**/api/v1/documents?*',route=>route.fulfill({json:{items:[],nextCursor:null}}));
  await page.route('**/api/users',route=>route.fulfill({json:{users:[]}}));
  await page.route('**/api/users/invitations',route=>{
    if(route.request().method()==='POST'){
      posted={data:route.request().postDataJSON(),csrf:route.request().headers()['x-csrf-token']};items=[invitation];
      return route.fulfill({status:201,json:{invitation,code}});
    }
    return route.fulfill({json:{enabled:true,invitations:items}});
  });
  await page.route('**/api/users/invitations/invite-id',route=>{revoked=true;items=[{...invitation,status:'revoked'}];return route.fulfill({json:{code:'ACCEPTED'}});});
  await page.goto('/');
  await page.getByRole('button',{name:'Пользователи',exact:true}).click();
  await page.getByRole('button',{name:'Приглашения',exact:true}).click();
  await expect(page.getByRole('combobox',{name:'Действует',exact:true})).toHaveValue('168');
  await page.getByRole('combobox',{name:'Действует',exact:true}).selectOption('24');
  await page.getByRole('button',{name:'Создать приглашение',exact:true}).click();
  expect(posted).toEqual({data:{email:null,lifetimeHours:24},csrf:'test-csrf'});
  const field=page.getByLabel('Ссылка регистрации',{exact:true});
  await expect(field).toBeVisible();const link=await field.inputValue();
  expect(new URL(link).hash).toBe('#invite='+code);
  const qr=page.getByRole('img',{name:'QR-код ссылки регистрации'});
  await expect(qr).toBeVisible();
  expect((await qr.boundingBox()).width).toBeGreaterThan(200);
  expect(await page.evaluate(()=>document.documentElement.scrollWidth)).toBeLessThanOrEqual(390);
  await qr.screenshot({path:testInfo.outputPath('registration-qr.png')});
  await page.getByRole('button',{name:'Отозвать',exact:true}).click();
  await expect(qr).toHaveCount(0);expect(revoked).toBeTruthy();
  // Simulate the friend's anonymous browser; verify the secret is removed
  // from the address bar and only sent to a CSRF-protected same-origin POST.
  admin=false;
  await page.route('**/api/auth/prepare-registration',route=>{
    prepared={data:route.request().postDataJSON(),csrf:route.request().headers()['x-csrf-token']};
    return route.fulfill({json:{prepared:true}});
  });
  await page.route('**/api/auth/login?register=true',route=>route.fulfill({body:'Google challenge',contentType:'text/plain'}));
  await page.goto('about:blank');
  await page.goto(link);
  await expect(page.getByRole('heading',{name:'Регистрация по приглашению'})).toBeVisible();
  expect(new URL(page.url()).hash).toBe('');
  await page.getByRole('button',{name:'Зарегистрироваться через Google',exact:true}).click();
  await expect(page).toHaveURL(/\/api\/auth\/login\?register=true$/);
  expect(prepared).toEqual({data:{code},csrf:'anon-csrf'});
});
