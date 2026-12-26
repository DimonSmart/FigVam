const {test, expect, bearer}=require('./fixtures');
const {randomUUID}=require('node:crypto');

test.use({locale:'en-US'});

test('English, Russian and Spanish application chrome persist independently of document content',async({page,request})=>{
  const id=randomUUID(),pageId=randomUUID(),screenId=randomUUID(),nodeId=randomUUID();
  const headers={Authorization:'Bearer '+bearer};
  const base='/api/v1/documents/'+id;
  async function post(url,data){const res=await request.post(url,{headers,data});expect(res.ok(),await res.text()).toBeTruthy();return res.json();}
  await post('/api/v1/documents',{documentId:id,name:'Русский документ / English title'});
  const command=(name,data)=>post(base+'/commands/'+name,{commandId:randomUUID(),...data});
  await command('add-page',{pageId,name:'Моя страница'});
  await command('add-screen',{pageId,screenId,name:'Home screen',dimensions:{width:480,height:320}});
  const number=value=>({type:'number',value});
  await command('add-node',{nodeId,parentId:screenId,kind:'Text',name:'User layer',
    properties:{x:number(20),y:number(20),width:number(300),height:number(48),text:{type:'string',value:'Не переводить / Do not translate'}}});
  async function signIn(){
    await expect(page.locator('#authentication-form')).toBeVisible();
    await page.locator('#token').fill(bearer);
    await page.locator('#authentication-form button[type=submit]').click();
  }
  await page.goto('/');
  await expect(page.locator('html')).toHaveAttribute('lang','en');
  await expect(page.getByLabel('Bearer token',{exact:true})).toBeVisible();
  await signIn();
  await expect(page.getByRole('heading',{name:'Documents',exact:true})).toBeVisible();
  await page.locator('#home-settings').click();
  await expect(page.locator('#application-language-settings')).toHaveValue('en');
  await page.locator('#home-documents').click();
  await page.getByRole('link',{name:'Русский документ / English title'}).click();
  await expect(page.locator('#document-title')).toHaveText('Русский документ / English title');
  await expect(page.locator('#document-mode-settings')).toContainText('Settings');
  await expect(page.locator('[data-visual-node="'+nodeId+'"]')).toContainText('Не переводить / Do not translate');
  await page.locator('.document-back').click();
  await page.locator('#home-settings').click();
  await expect(page.getByRole('heading',{name:'Interface language'})).toBeVisible();
  await page.locator('#application-language-settings').selectOption('ru');
  await expect(page.locator('html')).toHaveAttribute('lang','ru');
  await signIn();
  await page.getByRole('link',{name:'Русский документ / English title'}).click();
  await expect(page.locator('#document-title')).toHaveText('Русский документ / English title');
  await expect(page.locator('#document-mode-settings')).toContainText('Настройки');
  await expect(page.locator('[data-visual-node="'+nodeId+'"]')).toContainText('Не переводить / Do not translate');
  const before=await (await request.get(base+'/document.json',{headers})).json();
  await page.locator('.document-back').click();
  await page.locator('#home-settings').click();
  await page.locator('#application-language-settings').selectOption('es');
  await expect(page.locator('html')).toHaveAttribute('lang','es');
  await signIn();
  await page.getByRole('link',{name:'Русский документ / English title'}).click();
  await expect(page.locator('#document-title')).toHaveText('Русский документ / English title');
  await expect(page.locator('#document-mode-settings')).toContainText('Ajustes');
  await expect(page.locator('[data-visual-node="'+nodeId+'"]')).toContainText('Не переводить / Do not translate');
  await page.locator('.document-back').click();
  await page.locator('#home-settings').click();
  await page.locator('#application-language-settings').selectOption('ru');
  await expect(page.locator('html')).toHaveAttribute('lang','ru');
  await signIn();
  await page.reload();
  await expect(page.locator('html')).toHaveAttribute('lang','ru');
  await signIn();
  await page.getByRole('link',{name:'Русский документ / English title'}).click();
  await expect(page.locator('#document-title')).toHaveText('Русский документ / English title');
  expect(await (await request.get(base+'/document.json',{headers})).json()).toEqual(before);
  await page.goto('/');
  await signIn();
  await expect(page.getByRole('heading',{name:'Документы',exact:true})).toBeVisible();
  await page.locator('#home-settings').click();
  await page.locator('#application-language-settings').selectOption('en');
  await expect(page.locator('html')).toHaveAttribute('lang','en');
  await signIn();
  await expect(page.getByRole('heading',{name:'Documents',exact:true})).toBeVisible();
  expect((await page.context().cookies()).find(c=>c.name==='figvam-language')?.value).toBe('en');
});

test('unsupported browser language falls back to English; explicit language works before sign-in',async({browser,server})=>{
  const context=await browser.newContext({locale:'fr-FR',viewport:{width:320,height:640}});
  try {
    const page=await context.newPage();
    await page.goto(server.url);
    await expect(page.getByLabel('Bearer token',{exact:true})).toBeVisible();
    await expect(page.locator('html')).toHaveAttribute('lang','en');
    expect(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth)).toBe(true);
    await page.locator('#application-language-root').selectOption('ru');
    await expect(page.getByLabel('Bearer-токен',{exact:true})).toBeVisible();
    await expect(page.locator('html')).toHaveAttribute('lang','ru');
    await page.reload();
    await expect(page.getByLabel('Bearer-токен',{exact:true})).toBeVisible();
    await page.locator('#token').fill(bearer);
    await page.locator('#authentication-form button[type=submit]').click();
    await expect(page.getByRole('heading',{name:'Документы',exact:true})).toBeVisible();
    expect(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth)).toBe(true);
    await page.locator('#home-settings').click();
    await expect(page.locator('#application-language-settings')).toBeVisible();
  }finally{await context.close();}
});

test('Spanish browser language is detected before sign-in and on mobile',async({browser,server})=>{
  const context=await browser.newContext({locale:'es-ES',viewport:{width:320,height:640}});
  try {
    const page=await context.newPage();
    await page.goto(server.url);
    await expect(page.locator('html')).toHaveAttribute('lang','es');
    await expect(page.getByLabel('Token de acceso',{exact:true})).toBeVisible();
    await page.locator('#token').fill(bearer);
    await page.locator('#authentication-form button[type=submit]').click();
    await expect(page.getByRole('heading',{name:'Documentos',exact:true})).toBeVisible();
    expect(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth)).toBe(true);
    await page.locator('#home-settings').click();
    await expect(page.locator('#application-language-settings')).toHaveValue('es');
  }finally{await context.close();}
});
