const { test, expect, bearer } = require('./fixtures');
const { randomUUID } = require('node:crypto');
const number = value => ({ type:'number', value });
const visual = id => `[data-visual-node="${id}"]`;
async function open(page,request){
  const id=randomUUID(),pageId=randomUUID(),screenId=randomUUID(),ellipse=randomUUID();
  const base=`/api/v1/documents/${id}`,headers={Authorization:`Bearer ${bearer}`};
  const post=async(path,data)=>{const response=await request.post(path,{headers,data});expect(response.ok(),await response.text()).toBeTruthy();};
  const command=(name,data)=>post(`${base}/commands/${name}`,{commandId:randomUUID(),...data});
  await post('/api/v1/documents',{documentId:id,name:'Vector path'});
  await command('add-page',{pageId});await command('add-screen',{pageId,screenId,dimensions:{width:640,height:440}});
  await command('add-node',{nodeId:ellipse,parentId:screenId,kind:'Ellipse',properties:{x:number(410),y:number(100),width:number(120),height:number(90),backgroundColor:{type:'color',red:200,green:100,blue:30,alpha:255}}});
  await page.setViewportSize({width:1600,height:950});await page.goto(`/documents/${id}`);
  await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  await page.locator('#screens button.screen-select').click();await expect(page.locator(`#screen-boundary ${visual(ellipse)}`)).toBeVisible();
  await page.locator('#actual-size').click();await expect(page.locator('#connection-status')).toContainText('Подключено',{timeout:15000});
  const node=async nodeId=>{const r=await request.get(`${base}/nodes/${nodeId}?depth=0&fields=properties,kind`,{headers});expect(r.ok(),await r.text()).toBeTruthy();return (await r.json()).items[0];};
  return {ellipse,node};
}
const center=async locator=>{const box=await locator.boundingBox();return {x:box.x+box.width/2,y:box.y+box.height/2};};
async function drag(page,locator,dx,dy){const p=await center(locator);await page.mouse.move(p.x,p.y);await page.mouse.down();await page.mouse.move(p.x+dx,p.y+dy,{steps:5});await page.mouse.up();}

test('pen creates mixed segments; editing handles is zoom-stable, atomic, undoable and absent from Preview',async({page,request},testInfo)=>{
  const {node}=await open(page,request);const boundary=page.locator('#screen-boundary');
  const calls=[];await page.route('**/commands/edit-nodes',async route=>{calls.push(route.request().postDataJSON());await route.continue();});
  await page.getByRole('button',{name:'Добавить перо',exact:true}).click();
  await expect(page.getByRole('group',{name:'Редактирование контура'})).toBeVisible();
  const r=await boundary.boundingBox();
  await page.mouse.click(r.x+60,r.y+190);await page.mouse.click(r.x+130,r.y+190);
  await page.mouse.move(r.x+220,r.y+80);await page.mouse.down();await page.mouse.move(r.x+275,r.y+80,{steps:4});await page.mouse.up();
  await page.mouse.click(r.x+350,r.y+190);
  expect(calls).toHaveLength(0);await page.keyboard.press('Enter');
  const path=page.locator('#screen-boundary [data-semantic-role="Path"]');await expect(path).toHaveCount(1);
  await expect.poll(()=>calls.length).toBe(1);
  const id=await path.getAttribute('data-visual-node');
  const saved=(await node(id)).properties.pathData;expect(saved.points).toHaveLength(4);expect(saved.points[2].smooth).toBe(true);
  const outline=path.locator('svg[data-path-geometry] > path[data-path-outline]');const initial=await outline.getAttribute('d');expect(initial).toContain(' L ');expect(initial).toContain(' C ');
  if(await page.locator('.canvas-path-anchor').count()===0){await path.dblclick();}
  await expect(page.locator('.canvas-path-anchor')).toHaveCount(4);
  const anchor=page.locator('.canvas-path-anchor[data-path-point="2"]');await anchor.click();
  const handle=page.locator('.canvas-path-handle[data-path-side="outgoing"]');await expect(handle).toBeVisible();
  await page.mouse.move(10,10);const size=(await anchor.boundingBox()).width;await page.locator('#zoom-in').click();await expect(page.locator('#zoom-level')).toHaveText('125%');
  expect((await anchor.boundingBox()).width).toBeCloseTo(size,1);
  await drag(page,handle,15,20);await expect.poll(()=>calls.length).toBe(2);
  await expect.poll(async()=>await outline.getAttribute('d')).not.toBe(initial);
  await expect(page.locator('.canvas-path-anchor')).toHaveCount(4);
  const moved=await outline.getAttribute('d');await page.screenshot({path:testInfo.outputPath('bezier-edit.png')});
  await page.locator('#undo').click();await expect(outline).toHaveAttribute('d',initial);
  await expect(page.locator('.canvas-path-anchor')).toHaveCount(4);
  await page.locator('#redo').click();await expect(outline).toHaveAttribute('d',moved);
  await expect(page.locator('.canvas-path-anchor')).toHaveCount(4);
  const segment=page.locator('[data-path-segment="0"]');const middle=await segment.evaluate(el=>{const p=el.getPointAtLength(el.getTotalLength()/2),q=p.matrixTransform(el.getScreenCTM());return{x:q.x,y:q.y};});
  await page.mouse.click(middle.x,middle.y);await expect.poll(async()=>((await node(id)).properties.pathData.points.length)).toBe(5);
  await expect(page.locator('.canvas-path-anchor')).toHaveCount(5);
  await expect.poll(async()=>((await node(id)).properties.pathData.points.length)).toBe(5);
  await page.keyboard.press('Escape');await page.locator('#open-preview').click();
  await expect(page.locator('#preview-viewport '+visual(id)+' svg[data-path-geometry]')).toBeVisible();
  await expect(page.locator('#preview-viewport .canvas-path-anchor')).toHaveCount(0);
});

test('ellipse conversion preserves identity, dimensions, appearance and editable handles',async({page,request},testInfo)=>{
  const {ellipse,node}=await open(page,request);const shape=page.locator('#screen-boundary '+visual(ellipse));
  const boundary=page.locator('#screen-boundary'),before=await shape.boundingBox(),beforeScreen=await boundary.boundingBox();await shape.click({button:'right'});
  await page.getByRole('menuitem',{name:'Преобразовать в контур',exact:true}).click();
  await expect(shape).toHaveAttribute('data-semantic-role','Path');
  const after=await shape.boundingBox(),afterScreen=await boundary.boundingBox();expect(after.width).toBeCloseTo(before.width,1);expect(after.height).toBeCloseTo(before.height,1);expect(after.x-afterScreen.x).toBeCloseTo(before.x-beforeScreen.x,1);expect(after.y-afterScreen.y).toBeCloseTo(before.y-beforeScreen.y,1);
  const stored=await node(ellipse);expect(stored.kind).toBe('Path');expect(stored.properties.pathData.closed).toBe(true);expect(stored.properties.pathData.points).toHaveLength(4);
  await shape.dblclick();await expect(page.locator('.canvas-path-anchor')).toHaveCount(4);
  await page.locator('.canvas-path-anchor[data-path-point="1"]').click();await expect(page.locator('.canvas-path-handle')).toHaveCount(2);
  await page.screenshot({path:testInfo.outputPath('converted-ellipse.png')});
  await page.keyboard.press('Escape');await page.locator('#undo').click();await expect(shape).toHaveAttribute('data-semantic-role','Ellipse');
});
