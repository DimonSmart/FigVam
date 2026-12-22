const {test,expect,bearer}=require('./fixtures');
const {randomUUID}=require('node:crypto');

test('Design renders complete component instances without exposing private layers',async({server,page,request},testInfo)=>{
  test.setTimeout(90000);
  await page.setViewportSize({width:1440,height:940});
  const {createCoffeeUiKit}=await import('../../docs/examples/create-coffee-ui-kit.mjs');
  const kit=await createCoffeeUiKit(server.url,bearer);
  const base='/api/v1/documents/'+kit.documentId,headers={Authorization:'Bearer '+bearer};
  async function get(path){const r=await request.get(base+path,{headers});expect(r.ok(),await r.text()).toBeTruthy();return r.json();}
  async function post(name,data){const r=await request.post(base+'/commands/'+name,{headers,data:{commandId:randomUUID(),...data}});expect(r.ok(),await r.text()).toBeTruthy();return r.json();}
  const document=(await get('/document.json')).document,pageId=document.pages[0].id,screenId=randomUUID();
  await post('add-screen',{pageId,screenId,dimensions:{width:960,height:620},name:'Instance demonstration'});
  const first=randomUUID(),second=randomUUID(),slotChild=randomUUID();
  const number=value=>({type:'number',value});
  for(const [index,id,x] of [[0,first,40],[1,second,440]])
    await post('insert-component-instance',{nodeId:id,parentId:screenId,definitionId:kit.productCard,position:index,placement:{x:number(x),y:number(60)}});
  await post('add-node',{nodeId:slotChild,parentId:first,kind:'Text',properties:{text:{type:'string',value:'Editable slot'},width:number(120),height:number(24)}});
  await post('set-component-slot-content',{nodeId:first,slotId:kit.slotId,contentNodeIds:[slotChild]});
  await page.goto('/documents/'+kit.documentId);
  await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
  await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  await page.locator('#screens .screen-select').filter({hasText:'Instance demonstration'}).click();
  const canvas=page.locator('#screen-boundary');
  const one=canvas.locator('[data-visual-node="'+first+'"]'),two=canvas.locator('[data-visual-node="'+second+'"]');
  await expect(one).toContainText('Espresso beans');await expect(two).toContainText('Espresso beans');
  await expect(one).toContainText('Editable slot');
  // Click a private painted label, not a selectable internal layer.
  const textBox=await two.getByText('Espresso beans',{exact:true}).boundingBox();
  await page.mouse.click(textBox.x+textBox.width/2,textBox.y+textBox.height/2);
  const instance=page.getByRole('region',{name:'Экземпляр компонента',exact:true});
  await expect(instance).toBeVisible();
  await expect(page.locator('#layers [data-id="'+second+'"]')).toHaveAttribute('aria-selected','true');
  await expect(page.locator('#visual-property-width')).toHaveValue('320');
  await expect(page.locator('#visual-property-height')).toHaveValue('460');
  await expect(page.locator('#visual-property-backgroundColor')).toHaveCount(0);
  const privateIds=await two.locator('[data-design-component-owner="'+second+'"]').evaluateAll(els=>els.map(e=>e.dataset.visualNode));
  expect(privateIds.length).toBeGreaterThan(0);
  for(const id of privateIds)await expect(page.locator('#layers [data-id="'+id+'"]')).toHaveCount(0);
  const title=instance.locator('.component-property-value').filter({hasText:'Title'});
  await title.getByRole('textbox').fill('Decaf roast');
  await title.getByRole('button',{name:'Применить',exact:true}).click();
  await expect(two).toContainText('Decaf roast');
  await expect(one).toContainText('Espresso beans');
  const authored=(await get('/document.json')).document;
  expect(authored.nodes.find(n=>n.id===second).childIds).toEqual([]);
  expect(authored.nodes.find(n=>n.id===first).childIds).toEqual([slotChild]);
  // Explicit authored content is still selectable and editable.
  const slot=canvas.locator('[data-visual-node="'+slotChild+'"]');
  await slot.click();
  await expect(page.locator('#visual-property-text')).toHaveValue('Editable slot');
  await page.locator('#visual-property-text').fill('Updated slot');
  await expect(one).toContainText('Updated slot');
  await two.getByText('Decaf roast',{exact:true}).evaluate(el=>el.scrollIntoView());
  const rect=await two.getByText('Decaf roast',{exact:true}).boundingBox();
  await page.mouse.click(rect.x+rect.width/2,rect.y+rect.height/2);
  await expect(instance).toBeVisible();
  await page.screenshot({path:testInfo.outputPath('Design-ProductCard-Fixed.png'),animations:'disabled'});
  // Turning off fixture data must not hide an ordinary component.
  await page.locator('#canvas-view-trigger').click();
  await page.locator('#show-data-preview').click();
  await expect(two).toContainText('Decaf roast');
  await page.keyboard.press('Escape');
  await page.getByRole('button',{name:'Preview',exact:true}).click();
  await expect(page.locator('#preview-viewport')).toContainText('Decaf roast');
  await expect(page.locator('#preview-viewport')).toContainText('Updated slot');
  await page.screenshot({path:testInfo.outputPath('Preview-ProductCard-Fixed.png'),animations:'disabled'});
});
