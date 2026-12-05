const { test, expect, bearer } = require('./fixtures');
const { randomUUID } = require('node:crypto');
const n = value => ({ type: 'number', value });
const rgba = (red, green, blue, alpha = 255) => ({ type: 'color', red, green, blue, alpha });
const s = value => ({ type: 'string', value });
const e = value => ({ type: 'enum', value });
const visual = id => '[data-visual-node="' + id + '"]';

test('Composite Button has one functional surface in Design and Preview', async ({page,request}) => {
  const documentId=randomUUID(), pageId=randomUUID(), screenId=randomUUID(), destination=randomUUID();
  const owner=randomUUID(), disabled=randomUUID(), icon=randomUUID(), label=randomUUID(), disabledIcon=randomUUID(), definitionId=randomUUID();
  const base='/api/v1/documents/'+documentId, headers={Authorization:'Bearer '+bearer};
  async function post(path,data) {
    const r=await request.post(path,{headers,data}); expect(r.ok(),await r.text()).toBeTruthy(); return r.json();
  }
  let revision=0;
  async function command(name,data) {
    const r=await post(base+'/commands/'+name,{commandId:randomUUID(),...data});revision=r.revision;return r;
  }
  await post('/api/v1/documents',{documentId,name:'Button content E2E'});
  await command('add-page',{pageId});
  for (const id of [screenId,destination]) await command('add-screen',{pageId,screenId:id,dimensions:{width:800,height:500}});
  await command('edit-nodes',{expectedRevision:revision,operations:[
    {action:'add',nodeId:owner,parentId:screenId,kind:'Button',name:'Search action',properties:{x:n(30),y:n(30),width:n(200),height:n(56),text:s('Fallback'),gap:n(8),backgroundColor:rgba(17,34,51),hoverBackgroundColor:rgba(68,170,102),pressedBackgroundColor:rgba(170,51,68),focusBorderColor:rgba(238,204,17),focusBorderWidth:n(4)}},
    {action:'add',nodeId:icon,parentId:owner,kind:'Icon',properties:{iconName:s('search'),width:n(24),height:n(24)}},
    {action:'add',nodeId:label,parentId:owner,kind:'Text',properties:{text:s('Search'),width:n(70),height:n(24)}},
    {action:'add',nodeId:disabled,parentId:screenId,kind:'Button',name:'Disabled action',properties:{x:n(30),y:n(120),width:n(200),height:n(56),enabled:{type:'boolean',value:false}}},
    {action:'add',nodeId:disabledIcon,parentId:disabled,kind:'Icon',properties:{iconName:s('search')}}
  ]});
  await command('edit-nodes',{expectedRevision:revision,operations:[{action:'create-default-control-template',nodeId:owner,nodeIds:[definitionId]}]});
  for(const nodeId of [owner,disabled]) await command('create-scenario',{scenario:{id:randomUUID(),screenId,nodeId,event:0,actions:[{type:'navigate',screenId:destination}]}});
  const pinned=revision;
  await page.setViewportSize({width:1500,height:1000});
  await page.goto('/documents/'+documentId);
  await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
  await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  await page.locator('#screens .screen-select[data-screen-id="'+screenId+'"]').click();
  const design=page.locator('#screen-boundary').locator(visual(owner));
  await expect(design.locator(visual(icon))).toHaveCount(1);
  await expect(design.locator(visual(label))).toHaveCount(1);
  await expect(design.locator(':scope > .visual-surface')).toHaveText('');
  await expect(page.locator('#layers [data-id="'+owner+'"]')).toBeVisible();
  await page.getByRole('button',{name:'Preview',exact:true}).click();
  const preview=page.locator('#preview-viewport [data-preview-screen="'+screenId+'"]');
  const first=preview.locator(visual(owner)),blocked=preview.locator(visual(disabled));
  await expect(first.getByRole('button',{name:'Search action',exact:true})).toHaveCount(1);
  const inactive=blocked.getByRole('button',{name:'Disabled action',exact:true});
  await expect(inactive).toBeDisabled();
  const disabledBox=await blocked.locator(visual(disabledIcon)).boundingBox();
  expect(disabledBox).not.toBeNull();
  await page.mouse.click(disabledBox.x+disabledBox.width/2,disabledBox.y+disabledBox.height/2);
  await expect(preview).toBeVisible();
  const active=first.getByRole('button',{name:'Search action',exact:true});
  const iconBox=await first.locator(visual(icon)).boundingBox();
  expect(iconBox).not.toBeNull();
  await page.mouse.move(iconBox.x+iconBox.width/2,iconBox.y+iconBox.height/2);
  await expect(active).toHaveCSS('background-color','rgb(68, 170, 102)');
  await page.mouse.down();
  await expect(active).toHaveCSS('background-color','rgb(170, 51, 68)');
  await expect(active).toHaveCSS('outline-color','rgb(238, 204, 17)');
  await expect(preview).toBeVisible();
  await page.mouse.up();
  const target=page.locator('#preview-viewport [data-preview-screen="'+destination+'"]');
  await expect(target).toBeVisible();
  await page.getByRole('button',{name:'Сбросить Preview',exact:true}).click();
  await expect(active).toBeVisible();
  await active.focus();
  await page.keyboard.down('Space');
  await expect(active).toHaveCSS('background-color','rgb(170, 51, 68)');
  await expect(active).toHaveCSS('outline-color','rgb(238, 204, 17)');
  await expect(preview).toBeVisible();
  await page.keyboard.up('Space');
  await expect(target).toBeVisible();
  const read=await request.get(base+'/nodes/'+owner+'?fields=controlTemplate',{headers});
  expect(read.ok()).toBeTruthy();
  expect((await read.json()).revision).toBe(pinned);
});
