const { test, expect, bearer } = require('./fixtures');
const { show } = require('./ui-panels');
const { randomUUID } = require('node:crypto');
const { readFileSync } = require('node:fs');
const { join } = require('node:path');

// Reuse the repository's synthetic, tiny TTF instead of a system font.
const fixture = readFileSync(join(__dirname,'../FigVam.Server.Tests/McpAssetFontFixtures.cs'),'utf8');
const font = Buffer.from(fixture.match(/"font\/ttf", Convert.FromBase64String\("([^"]+)"\)/)[1], 'base64');

test('uploads a font from the document library, previews it and suggests it in the inspector', async ({page,request})=>{
  const id=randomUUID(),pageId=randomUUID(),screenId=randomUUID(),nodeId=randomUUID();
  const base='/api/v1/documents/'+id, headers={Authorization:'Bearer '+bearer};
  async function post(url,data){
    const response=await request.post(url,{headers,data});
    expect(response.ok(),await response.text()).toBeTruthy();
  }
  await post('/api/v1/documents',{documentId:id,name:'Font library'});
  for(const [command,data] of [
    ['add-page',{pageId}],
    ['add-screen',{pageId,screenId,dimensions:{width:640,height:480}}],
    ['add-node',{nodeId,parentId:screenId,kind:'Text',properties:{text:{type:'string',value:'Example'}}}],
  ])await post(base+'/commands/'+command,{commandId:randomUUID(),...data});
  await page.goto('/documents/'+id);
  await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
  await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  await show(page,'fonts');
  await page.getByRole('button',{name:'Загрузить шрифт'}).click();
  await page.getByLabel('Семейство',{exact:true}).fill('Audit Font');
  await page.getByLabel('Файл шрифта').setInputFiles({name:'audit.ttf',mimeType:'font/ttf',buffer:font});
  await page.getByRole('button',{name:'Загрузить',exact:true}).click();
  await expect(page.getByText('Начертание загружено.')).toBeVisible();
  await expect(page.getByRole('heading',{name:'Audit Font',exact:true})).toBeVisible();
  await expect(page.getByLabel('Образец начертания')).toHaveText('Аа Бб · Aa Bb 0123');
  const response=await request.get(base+'/assets',{headers});
  const manifest=await response.json();
  expect(manifest.fonts[0]).toMatchObject({name:'Audit Font',faces:[{name:'Regular',weightFrom:400,weightTo:400}]});
  await show(page,'layers');
  await page.locator('#screens .screen-select').first().click();
  await page.locator('#layers [data-id="'+nodeId+'"]').press('Enter');
  await show(page,'design');
  const input=page.locator('#visual-property-fontFamily');
  await expect(input).toBeVisible();
  await input.focus();
  await expect(input).toHaveAttribute('list',/.+/);
  const list=await input.getAttribute('list');
  await expect(page.locator('datalist[id="'+list+'"] option')).toHaveAttribute('value','Audit Font');
  await input.fill('Audit Font');
  await input.press('Tab');
  await expect.poll(async()=> (await (await request.get(base+'/nodes?screenId='+screenId+'&fields=properties',{headers})).json()).items
    .find(node=>node.id===nodeId).properties.fontFamily?.value).toBe('Audit Font');
});

const {openMcp}=require('./synchronization-mcp');
const woff2= Buffer.from(fixture.match(/"font\/woff2", Convert.FromBase64String\("([^"]+)"\)/)[1], 'base64');
const liveUrl='https://fonts.gstatic.com/s/oswald/v57/TK3_WkUHHAIjg75cFRf3bXL8LICs1_FvsUZiZQ.woff2';
const failedUrl='https://fonts.gstatic.com/s/figvamnonexistent/v1/not-found.woff2';
async function setupExternal(page,request,server,name,url){
  const id=randomUUID(),pageId=randomUUID(),screenId=randomUUID(),nodeId=randomUUID();
  const base='/api/v1/documents/'+id,headers={Authorization:'Bearer '+bearer};
  async function post(url,data){const response=await request.post(url,{headers,data});expect(response.ok(),await response.text()).toBeTruthy();}
  await post('/api/v1/documents',{documentId:id,name:'External font library'});
  for(const [command,data] of [
    ['add-page',{pageId}],['add-screen',{pageId,screenId,dimensions:{width:640,height:480}}],
    ['add-node',{nodeId,parentId:screenId,kind:'Text',properties:{text:{type:'string',value:'EXTERNAL FONT 0123'},
      fontFamily:{type:'string',value:name},fontSize:{type:'number',value:32},width:{type:'number',value:400},
      height:{type:'number',value:64}}}]
  ])await post(base+'/commands/'+command,{commandId:randomUUID(),...data});
  await page.goto('/documents/'+id);
  await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
  await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  await show(page,'fonts');
  await page.getByRole('button',{name:'Загрузить шрифт'}).click();
  await page.getByLabel('Семейство',{exact:true}).fill(name);
  await page.getByLabel('Источник шрифта').selectOption('external');
  expect(await page.getByLabel('Файл шрифта').count()).toBe(0);
  await page.getByLabel('URL шрифта (WOFF2)').fill('https://127.0.0.1/s/a/v1/b.woff2');
  await page.getByRole('button',{name:'Добавить',exact:true}).click();
  await expect(page.getByRole('alert')).toContainText('fonts.gstatic.com');
  await page.getByLabel('URL шрифта (WOFF2)').fill(url);
  await page.getByRole('button',{name:'Добавить',exact:true}).click();
  await expect(page.getByText('Изменения шрифта сохранены.')).toBeVisible();
  await expect(page.getByRole('heading',{name,exact:true})).toBeVisible();
  const manifest=await (await request.get(base+'/assets',{headers})).json();
  expect(manifest.assets).toEqual([]);
  expect(manifest.fonts[0].faces[0]).toMatchObject({name:'Regular',externalUrl:url,assetId:null});
  return {id,base,headers,screenId,nodeId,manifest};
}
test('registers a CDN font in the browser without an asset and renders a diagnosed fallback on network failure',async({page,request,server})=>{
  test.setTimeout(90000);
  const hits=[];
  // Synthetic deterministic response in the browser only; server capture really tries the absent CDN URL.
  await page.route(failedUrl,route=>{
    hits.push(route.request().headers());
    return route.fulfill({status:200,contentType:'font/woff2',headers:{'Access-Control-Allow-Origin':'*'},body:woff2});
  });
  const g=await setupExternal(page,request,server,'CDN Font',failedUrl);
  await expect(page.getByLabel('Образец начертания')).toHaveText('Аа Бб · Aa Bb 0123');
  expect(hits.length).toBeGreaterThan(0);
  expect(hits.every(h=>!h.cookie&&!h.authorization&&!h.referer)).toBe(true);
  await page.unroute(failedUrl);
  await page.route(failedUrl,route=>route.abort());
  const mcp=await openMcp(page,server,45000);
  const listed=(await mcp.call('list_assets')).structuredContent;
  expect(listed.assets).toEqual([]);
  const family=listed.fonts[0],face=family.faces[0];
  const schema=(await mcp.call('get_command_schema',{command:'set_external_font'})).structuredContent;
  expect(schema.supportsStandalone).toBe(true);
  const render=await mcp.call('render_screen',{screenId:g.screenId,revision:listed.revision});
  expect(render.content.some(part=>part.type==='image'&&part.data.length>0)).toBe(true);
  expect(render.structuredContent.fontDiagnostics).toEqual(['CDN Font']);
  const result=await mcp.call('set_external_font',{expectedRevision:listed.revision,externalUrl:null,font:{
      familyId:family.id,familyName:family.name,faceId:face.id,faceName:face.name,weightFrom:400,weightTo:400,style:"Normal"}});
  expect(result.structuredContent.revision).toBe(listed.revision+1);
  expect((await mcp.call('list_assets')).structuredContent.fonts).toEqual([]);
});
test('loads an actual public Google Fonts WOFF2 in browser and MCP capture (opt-in network smoke)',async({page,request,server})=>{
  test.skip(process.env.FIGVAM_LIVE_CDN_TEST!=='1','Opt-in real network smoke; not a repeatable offline CI fixture.');
  test.setTimeout(90000);
  const responses=[];
  page.on('response',response=>{if(response.url()===liveUrl)responses.push(response.status());});
  const g=await setupExternal(page,request,server,'Oswald External',liveUrl);
  await expect(page.getByLabel('Образец начертания')).toHaveText('Аа Бб · Aa Bb 0123',{timeout:15000});
  expect(responses).toContain(200);
  const mcp=await openMcp(page,server,45000);
  const listed=(await mcp.call('list_assets')).structuredContent;
  const render=await mcp.call('render_screen',{screenId:g.screenId,revision:listed.revision});
  expect(render.content.some(part=>part.type==='image'&&part.data.length>0)).toBe(true);
  expect(render.structuredContent.fontDiagnostics).toEqual([]);
});
