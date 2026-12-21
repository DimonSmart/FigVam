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
