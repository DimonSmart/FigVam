const {test, expect, bearer}=require('./fixtures');
const {openAccountMcp}=require('./mcp-account-helpers');
test('MCP account settings are usable on mobile without any open document',async({page,server,request})=>{
  await page.setViewportSize({width:390,height:844});
  await page.goto(server.url);
  await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
  await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  const panel=await openAccountMcp(page);
  const toggle=panel.getByRole('switch',{name:'Разрешить MCP-доступ'});
  await expect(toggle).toHaveAttribute('aria-checked','false');
  const address=panel.getByLabel('Адрес MCP-сервера');
  const copy=panel.getByRole('button',{name:'Копировать адрес'});
  for(const width of [390,1280]){
    await page.setViewportSize({width,height:844});
    await address.focus();
    await expect(address).toBeFocused();
    const focus=await address.evaluate((input,button)=>{
      const a=input.getBoundingClientRect(), b=button.getBoundingClientRect(), style=getComputedStyle(input);
      const outline=parseFloat(style.outlineWidth)+parseFloat(style.outlineOffset);
      return {visible:style.outlineStyle!=='none'&&outline>0,clearance:Math.max(b.left-a.right,b.top-a.bottom)-outline};
    },await copy.elementHandle());
    expect(focus.visible).toBe(true);
    expect(focus.clearance).toBeGreaterThanOrEqual(0);
  }
  await page.setViewportSize({width:390,height:844});
  await expect(panel.getByText('Нет редактируемых документов.')).toBeVisible();
  await toggle.click();
  await expect(toggle).toHaveAttribute('aria-checked','true');
  await panel.getByRole('button',{name:'Создать API-токен'}).click();
  const secret=panel.getByLabel('Новый API-токен');
  await expect(secret).toBeVisible();
  const token=await secret.inputValue();
  const status=await request.get(server.url+'/api/v1/account/mcp-access',{headers:{Authorization:'Bearer '+bearer}});
  expect(await status.json()).toMatchObject({enabled:true,documentIds:[],documentLimit:8});
  await toggle.click();
  await expect(toggle).toHaveAttribute('aria-checked','false');
  await expect(secret).toHaveCount(0);
  expect((await request.get(server.url+'/mcp',{headers:{Authorization:'Bearer '+token}})).status()).toBe(401);
  expect(await page.evaluate(()=>document.documentElement.scrollWidth)).toBeLessThanOrEqual(390);
});
