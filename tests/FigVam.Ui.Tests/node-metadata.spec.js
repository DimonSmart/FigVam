const { test, expect, bearer } = require('./fixtures');
const { randomUUID } = require('node:crypto');

async function setup(page, request, name, nodes) {
 const documentId=randomUUID(), pageId=randomUUID(), screenId=randomUUID();
 const headers={Authorization:`Bearer ${bearer}`}, base=`/api/v1/documents/${documentId}`;
 async function post(path,data) { const response=await request.post(path,{headers,data}); expect(response.ok(),await response.text()).toBeTruthy(); }
 const command=(name,data)=>post(`${base}/commands/${name}`,{commandId:randomUUID(),...data});
 await post('/api/v1/documents',{documentId,name});
 await command('add-page',{pageId});
 await command('add-screen',{pageId,screenId,dimensions:{width:800,height:600}});
 for (const node of nodes) {
  await command('add-node',{nodeId:node.id,parentId:screenId,kind:'Frame'});
  await command('set-node-name',{nodeId:node.id,name:node.name});
  if (node.semanticKey) await command('set-node-semantic-key',{nodeId:node.id,semanticKey:node.semanticKey});
 }
 await page.goto(`/documents/${documentId}`);
 await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
 await page.getByRole('button',{name:'Продолжить',exact:true}).click();
 await page.locator('#screens button.screen-select').first().click();
 return {command,screenId,base,headers};
}
test('node metadata supports confirmation, lost response retry, deletion and viewer', async ({ page, request }) => {
 const node='11111111-1111-1111-1111-111111111111';
 const fixture=await setup(page,request,'Metadata',[{id:node,name:'Original',semanticKey:'old'}]);
 await page.getByRole('treeitem').first().click(); await expect(page.locator('#node-name')).toHaveValue('Original');
 let lost=true, bodies=[], committedRevision;
 let release;
 const gate=new Promise(resolve=>{release=resolve;});
 await page.route('**/commands/set-node-*', async route=>{
  const body=route.request().postDataJSON(); bodies.push(body);
  if(body.name === 'Gone') { await fixture.command('delete-node',{nodeId:node}); return route.fulfill({status:404,json:{code:'NODE_NOT_FOUND'}}); }
  if(lost){
   lost=false;
   await gate;
   const response=await route.fetch();
   expect(response.ok()).toBeTruthy();
   committedRevision=(await response.json()).revision;
   return route.abort();
  }
  await route.continue();
 });
 const treeItem=page.getByRole('treeitem').first();
 await page.locator('#node-name').fill('Updated');
 await page.locator('#node-name').press('Enter');
 try {
  await expect.poll(()=>bodies.length).toBe(1);
  // Before the server receives the command, the tree must not show an optimistic rename.
  await expect(treeItem).toContainText('Original');
 } finally { release(); }
 await expect(page.locator('#node-metadata-error')).toContainText('Результат неизвестен');
 const retry=page.locator('#node-metadata-retry');
 await expect(retry).toBeVisible();
 expect(bodies).toHaveLength(1);
 // The server has committed the edit: SSE may update the tree before the retry ACK.
 const retryResponse=page.waitForResponse(response=>response.url().endsWith('/commands/set-node-name') && response.request().method()==='POST');
 await retry.click();
 const replay=await retryResponse;
 expect(replay.ok()).toBeTruthy();
 expect((await replay.json()).revision).toBe(committedRevision);
 await expect(retry).toBeHidden();
 await expect(page.locator('#node-name')).toHaveValue('Updated');
 await expect(treeItem).toContainText('Updated');
 await expect(page.locator('#node-key')).toBeEditable();
 expect(bodies).toHaveLength(2); expect(bodies[1]).toEqual(bodies[0]);
 await page.locator('#node-key').fill(''); await page.locator('#node-key').press('Enter'); await expect.poll(()=>bodies.length).toBe(3); expect(bodies[2].tag).toBeNull();
 await expect(page.locator('#node-key')).toHaveValue(''); await expect(page.locator('#node-name')).toBeEditable(); await page.locator('#node-name').fill('Gone'); await page.locator('#node-name').press('Enter'); await expect(page.locator('#inspector-selection')).toHaveText('Выберите слой.');
 const viewerNode='33333333-3333-3333-3333-333333333333';
 await fixture.command('add-node',{nodeId:viewerNode,parentId:fixture.screenId,kind:'Frame'});
 await fixture.command('set-node-name',{nodeId:viewerNode,name:'Updated'});
 await page.route('**/api/v1/documents?*',async route=>{const response=await route.fetch(), body=await response.json();body.items=body.items.map(item=>({...item,role:'Viewer'}));await route.fulfill({response,json:body});});
 await page.reload(); await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer); await page.getByRole('button',{name:'Продолжить',exact:true}).click(); await page.getByRole('button',{name:/Экран /}).click(); await page.getByRole('treeitem').first().click(); await expect(page.locator('#node-name')).toHaveValue('Updated'); await expect(page.locator('#node-name')).toHaveAttribute('readonly'); await expect(page.getByRole('button',{name:'Сохранить имя'})).toBeHidden();
});

test('late metadata responses cannot affect a new selection and active access refusal closes the document', async ({ page, request }) => {
 const first='11111111-1111-1111-1111-111111111111', second='22222222-2222-2222-2222-222222222222';
 await setup(page,request,'Stale metadata',[{id:first,name:'First'},{id:second,name:'Second'}]);
 let release, entered; const waiting = new Promise(resolve => entered=resolve), gate = new Promise(resolve => release=resolve);
 await page.route(`**/nodes/${first}?*`, async route=>{ entered(); await gate; await route.fulfill({status:401,json:{}}); });
 await page.route(`**/nodes/${second}?*`, route=>route.fulfill({json:{revision:Number(new URL(route.request().url()).searchParams.get('revision')),items:[{id:second,name:'Second',tag:null}]}}));
 await page.getByRole('treeitem').first().click(); await waiting;
 await page.getByRole('treeitem').nth(1).click(); await expect(page.locator('#node-name')).toHaveValue('Second'); const late = page.waitForResponse(response => response.url().includes(`/nodes/${first}?`) && response.status() === 401); release(); await late;
 await expect(page.locator('#editor-view')).toBeVisible(); await expect(page.locator('#node-name')).toHaveValue('Second');
 await page.unroute(`**/nodes/${first}?*`); await page.route(`**/nodes/${first}?*`, route=>route.fulfill({status:403,json:{}}));
 await page.getByRole('treeitem').first().click(); await expect(page.locator('#editor-view')).toBeHidden();
});

test('layer label reads existing semanticKey and finds both layers with the same tag', async ({ page, request }) => {
 const first=randomUUID(), second=randomUUID();
 const {base,headers,screenId}=await setup(page,request,'Layer tags',[
  {id:first,name:'First action',semanticKey:'submit'},{id:second,name:'Second action'}
 ]);
 const field=page.getByRole('textbox',{name:'Метка',exact:true});
 await page.getByRole('treeitem',{name:/First action/}).click();
 await expect(field).toHaveValue('submit');
 await expect(field).toHaveAccessibleDescription(/Метка для поиска/);
 await page.getByRole('treeitem',{name:/Second action/}).click();
 await expect(field).toHaveValue('');
 await field.fill('   ');
 await field.press('Enter');
 await expect(page.locator('#node-metadata-error')).toContainText('Метка не может состоять из одних пробелов.');
 const pending=page.waitForResponse(r=>r.request().method()==='POST'&&r.url().endsWith('/commands/set-node-tag'));
 await field.fill('submit');
 await field.press('Enter');
 const saved=await pending;
 expect(saved.ok(),await saved.text()).toBe(true);
 expect(saved.request().postDataJSON().tag).toBe('submit');
 const response=await request.get(base+'/nodes?screenId='+screenId+'&semanticKey=submit&fields=name,semanticKey',{headers});
 expect(response.ok(),await response.text()).toBe(true);
 expect((await response.json()).items.map(n=>[n.id,n.semanticKey]).sort()).toEqual([[first,'submit'],[second,'submit']].sort());
 const canonical=await request.get(base+'/nodes?screenId='+screenId+'&tag=submit&fields=name,tag',{headers});
 expect(canonical.ok(),await canonical.text()).toBe(true);
 expect((await canonical.json()).items.map(n=>[n.id,n.tag]).sort()).toEqual([[first,'submit'],[second,'submit']].sort());
 expect((await request.get(base+'/nodes?screenId='+screenId+'&tag=submit&semanticKey=other',{headers})).status()).toBe(400);
 const incompatible=await request.post(base+'/commands/set-node-tag',{headers,data:{commandId:randomUUID(),nodeId:second,tag:'new',semanticKey:'other'}});
 expect(incompatible.status()).toBe(400);
 expect((await (await request.get(base+'/nodes/'+second+'?fields=tag,semanticKey',{headers})).json()).items[0]).toMatchObject({tag:'submit',semanticKey:'submit'});
});
