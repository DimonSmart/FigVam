const { test, expect, bearer } = require('./fixtures');
const { randomUUID } = require('node:crypto');
const { performance } = require('node:perf_hooks');
const fs = require('node:fs');
const path = require('node:path');

const id = n => '00000000-0000-4000-8000-' + String(n).padStart(12, '0');
const number = value => ({ type: 'number', value });
const geometry = (x,y,width,height) => ({ x:number(x), y:number(y), width:number(width), height:number(height) });
const output = process.env.FIGVAM_BENCH_OUTPUT;
if (!output) throw new Error('Set FIGVAM_BENCH_OUTPUT to an absolute output directory');

test('compare browser editor on a deterministic document', async ({ page, request, server }, info) => {
  test.setTimeout(300000);
  const size = 100;
  const documentId=id(1), pageId=id(2), screen=id(3), target=id(4), base='/api/v1/documents/'+documentId;
  const headers = { Authorization: 'Bearer '+bearer };
  async function post(url,data) {
    const response = await request.post(url,{headers,data});
    expect(response.ok(),await response.text()).toBeTruthy();
    return response.json();
  }
  const command = (name,data) => post(base+'/commands/'+name,{commandId:randomUUID(),...data});
  await post('/api/v1/documents',{documentId,name:'Frontend benchmark'});
  await command('add-page',{pageId});
  await command('add-screen',{pageId,screenId:screen,dimensions:{width:800,height:600}});
  const themeColor=id(203);
  const color=(red,green,blue)=>({expression:'literal',value:{type:'color',red,green,blue,alpha:255}});
  await command('add-token',{tokenId:themeColor,name:'Benchmark theme color',type:0,values:{Light:color(211,239,224),Dark:color(18,60,72)}});
  await command('add-node',{nodeId:target,parentId:screen,kind:'Button',properties:{...geometry(40,40,160,48),text:{type:'string',value:'Edit me'},backgroundColor:{type:'token',tokenId:themeColor}}});
  for(let i=0;i<size;i++) await command('add-node',{nodeId:id(10+i),parentId:screen,kind:'Text',
    properties:{...geometry(20+(i%10)*76,130+Math.floor(i/10)*38,70,28),text:{type:'string',value:'Item '+i}}});

  // Seed real resources and interactions, without changing the performance scene.
  const typographyId=id(200),styleId=id(201);
  const typography={expression:'literal',value:{type:'typography',fontFamily:'Arial',fontSize:16,fontWeight:400,lineHeight:1.25,letterSpacing:2}};
  const tokenAck=await command('add-token',{tokenId:typographyId,name:'Benchmark typography',type:2,values:{Light:typography,Dark:typography}});
  await command('upsert-style',{expectedRevision:tokenAck.revision,style:{id:styleId,name:'Benchmark text style',type:0,fields:{typography:{type:'token',tokenId:typographyId}}}});
  await command('create-scenario',{scenario:{id:id(202),screenId:screen,nodeId:target,event:0,actions:[{type:'resetPreview'}]}});

  // Measure on a fresh process using the persisted fixture and its normal write budget.
  await server.restart();
  const rateLimited = [];
  page.on('response', response => {
    if (response.status() === 429) rateLimited.push(`${response.request().method()} ${response.url()}`);
  });

  await page.setViewportSize({width:1800,height:1100});
  const times={};
  async function time(name, action) {const start=performance.now();await action();times[name]=performance.now()-start;}
  await time('initialLoadMs',async()=>{
    await page.goto(server.url+'/documents/'+documentId);
    await expect(page.getByLabel('Bearer-токен',{exact:true})).toBeVisible();
  });
  await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
  await time('openDocumentMs',async()=>{
    await page.getByRole('button',{name:'Продолжить',exact:true}).click();
    await expect(page.locator('#screens button.screen-select').first()).toBeVisible();
  });
  await time('largeScreenMs',async()=>{
    await page.locator('#screens button.screen-select').first().click();
    await expect(page.locator('#screen-boundary [data-visual-node]')).toHaveCount(size+1);
    await expect(page.locator('#connection-status')).toContainText('Подключено',{timeout:15000});
  });
  await page.locator('#actual-size').click();
  const node=page.locator('[data-visual-node="'+target+'"]');
  await time('selectionMs',async()=>{
    await node.locator('.visual-surface').click();
    await expect(page.locator('#visual-property-text')).toBeVisible();
  });
  await page.evaluate(()=>document.fonts.ready);
  fs.mkdirSync(output,{recursive:true});
  await page.screenshot({path:path.join(output,'selected-'+info.repeatEachIndex+'.png'),animations:'disabled'});
  await time('propertyEditMs',async()=>{
    await page.locator('#visual-property-text').fill('Edited text');
    await expect(page.locator('#visual-inspector-status')).toHaveText('Свойства сохранены.');
  });
  const box=await node.boundingBox();
  expect(box).not.toBeNull();
  const x=box.x+box.width/2,y=box.y+box.height/2;
  await page.mouse.move(x,y);
  await page.mouse.down();
  await page.evaluate(()=>{
    window.__benchFrames=[];
    let previous=performance.now();
    window.__benchRaf=requestAnimationFrame(function frame(now){
      window.__benchFrames.push(now-previous); previous=now;
      window.__benchRaf=requestAnimationFrame(frame);
    });
  });
  await time('dragMs',async()=>{
    await page.mouse.move(x+60,y+30,{steps:60});
    await expect(node).toHaveCSS('left','100px');
  });
  const frames=await page.evaluate(()=>{
    cancelAnimationFrame(window.__benchRaf);
    return window.__benchFrames;
  });
  await page.mouse.up();
  await expect(page.locator('#canvas-edit-status')).toHaveText('Геометрия сохранена.');
  expect(frames.length).toBeGreaterThan(0);
  const sorted=[...frames].sort((a,b)=>a-b);
  times.dragP95FrameMs=sorted[Math.min(sorted.length-1,Math.floor(sorted.length*.95))];
  times.dragSlowFramesPercent=100*frames.filter(x=>x>33.4).length/frames.length;
  const cdp=await page.context().newCDPSession(page);
  await cdp.send('HeapProfiler.collectGarbage');
  const heap=await cdp.send('Runtime.getHeapUsage');
  times.heapBytes=heap.usedSize;
  await page.getByRole('button',{name:'Preview',exact:true}).click();
  await expect(page.locator('#editor-preview')).toBeVisible();
  await expect(page.locator('#preview-viewport [data-visual-node]')).toHaveCount(size+1);
  await expect(page.locator('#preview-render-status')).toHaveText('');
  await page.screenshot({path:path.join(output,'preview-'+info.repeatEachIndex+'.png'),animations:'disabled'});
  const themes=page.getByRole('group',{name:'Тема',exact:true});
  const light=themes.getByRole('button',{name:'Светлая тема',exact:true});
  const dark=themes.getByRole('button',{name:'Тёмная тема',exact:true});
  const previewTarget=page.locator('#preview-viewport [data-visual-node="'+target+'"] > .visual-surface');
  await expect(light).toHaveAttribute('aria-pressed','true');
  await expect(previewTarget).toHaveCSS('background-color','rgb(211, 239, 224)');
  await dark.click();
  await expect(dark).toHaveAttribute('aria-pressed','true');
  await expect(light).toHaveAttribute('aria-pressed','false');
  await expect(previewTarget).toHaveCSS('background-color','rgb(18, 60, 72)');
  await expect(page.locator('#preview-viewport [data-visual-node]')).toHaveCount(size+1);
  await expect(page.locator('#preview-render-status')).toHaveText('');
  await page.screenshot({path:path.join(output,'preview-dark-'+info.repeatEachIndex+'.png'),animations:'disabled'});
  await page.getByRole('button',{name:'Вернуться в редактор',exact:true}).click();
  // Capture chrome states only after their model-driven surfaces are visible.
  const capture=async name=>{if(name!=='catalog')await expect(page.locator('#status')).toHaveText('',{timeout:10000});await page.evaluate(async()=>{await document.fonts.ready;await new Promise(resolve=>requestAnimationFrame(()=>requestAnimationFrame(resolve)));});await page.screenshot({path:path.join(output,name+'-'+info.repeatEachIndex+'.png'),animations:'disabled'});};
  for(const menu of ['share','mcp','file']){
    const trigger=page.locator('[data-editor-menu="'+menu+'"] > summary');
    await trigger.click();
    await expect(page.locator('[data-editor-menu="'+menu+'"]')).toHaveAttribute('open','');
    await capture('menu-'+menu);
    await trigger.click();
  }
  await page.locator('#document-mode-library').click();
  await page.locator('#library-tokens').click();
  await expect(page.locator('#token-workspace')).toBeVisible();
  await expect(page.locator('#tokens-list')).toContainText('Benchmark typography');
  await page.getByRole('button',{name:'Benchmark typography',exact:true}).click();
  await expect(page.locator('#token-detail-title')).toHaveText('Benchmark typography');
  await capture('tokens');
  await page.locator('#library-styles').click();
  await expect(page.locator('#styles-total')).toHaveText('Стили: 1');
  await Promise.all([page.waitForResponse(response=>response.url().includes('/styles/'+styleId+'/usages')&&response.ok()),page.locator('#styles-list').selectOption(styleId)]);
  await expect(page.locator('#styles-name')).toHaveValue('Benchmark text style');
  await capture('styles');
  await page.locator('#document-mode-editor').click();
  await page.locator('#tab-layers').click();
  await page.locator('#tab-prototype').click();
  await expect(page.locator('#shell-prototype')).toBeVisible();
  await expect(page.locator('#scenarios-count')).toBeVisible();
  await expect(page.locator('#scenarios-list .scenario-entry')).toHaveCount(1);
  await capture('interactions');
  await page.locator('#tab-design').click();
  // Reuse the same browser and session to detect retained workspaces/render resources.
  await time('repeatedNavigationMs',async()=>{
    for(let i=0;i<3;i++){
      await page.getByRole('button',{name:'Preview',exact:true}).click();
      await expect(page.locator('#preview-viewport [data-visual-node]')).toHaveCount(size+1);
      await page.getByRole('button',{name:'Вернуться в редактор',exact:true}).click();
      await page.locator('#editor-design a[href="/"]').click();
      await expect(page.locator('#documents-view')).toBeVisible();
      const link=page.locator('a[href="/documents/'+documentId+'"]');
      await expect(link).toBeVisible();
      if(i===0)await capture('catalog');
      await link.click();
      await expect(page.locator('#screens button.screen-select').first()).toBeVisible();
      await page.locator('#screens button.screen-select').first().click();
      await expect(page.locator('#screen-boundary [data-visual-node]')).toHaveCount(size+1);
      await expect(page.locator('#connection-status')).toContainText('Подключено',{timeout:15000});
      await page.locator('[data-visual-node="'+target+'"] .visual-surface').click();
      await expect(page.locator('#visual-property-text')).toBeVisible();
      const edited='Edited again '+i;
      const saved=page.waitForResponse(response=>response.url().endsWith('/commands/set-node-properties') && response.request().method()==='POST' && response.request().postDataJSON().properties?.text?.value===edited);
      await page.locator('#visual-property-text').fill(edited);
      const response=await saved;
      expect(response.ok(),await response.text()).toBeTruthy();
      await expect(page.locator('[data-visual-node="'+target+'"] .visual-surface')).toHaveText(edited);
    }
  });
  await cdp.send('HeapProfiler.collectGarbage');
  times.heapAfterNavigationBytes=(await cdp.send('Runtime.getHeapUsage')).usedSize;
  await page.setViewportSize({width:390,height:844});
  await page.screenshot({path:path.join(output,'mobile-'+info.repeatEachIndex+'.png'),animations:'disabled'});
  await page.setViewportSize({width:1800,height:1100});
  const memory=[];
  const measure=async cycle=>{await cdp.send('HeapProfiler.collectGarbage');const heap=await cdp.send('Runtime.getHeapUsage');memory.push({cycle,usedSize:heap.usedSize});};
  await measure(0);
  for(let cycle=1;cycle<=20;cycle++){
    await page.getByRole('button',{name:'Preview',exact:true}).click();
    await expect(page.locator('#preview-viewport [data-visual-node]')).toHaveCount(size+1);
    await page.getByRole('button',{name:'Вернуться в редактор',exact:true}).click();
    await page.locator('#editor-design a[href="/"]').click();
    const link=page.locator('a[href="/documents/'+documentId+'"]');
    await expect(link).toBeVisible();await link.click();
    await page.locator('#screens button.screen-select').first().click();
    await expect(page.locator('#screen-boundary [data-visual-node]')).toHaveCount(size+1);
    await expect(page.locator('#connection-status')).toContainText('Подключено',{timeout:15000});
    await page.locator('[data-visual-node="'+target+'"] .visual-surface').click();
    await expect(page.locator('#visual-property-text')).toBeVisible();
    if(cycle%5===0)await measure(cycle);
  }
  const sustained=memory.slice(2).every((m,i)=>m.usedSize>memory[i+1].usedSize)&&memory[4].usedSize>memory[1].usedSize*1.15+1048576;
  fs.writeFileSync(path.join(output,'memory-'+info.repeatEachIndex+'.json'),JSON.stringify({samples:memory,sustained},null,2));
  if(sustained){
    const snapshot=path.join(output,'heap-'+info.repeatEachIndex+'.heapsnapshot');
    fs.writeFileSync(snapshot,'');
    cdp.on('HeapProfiler.addHeapSnapshotChunk',event=>fs.appendFileSync(snapshot,event.chunk));
    await cdp.send('HeapProfiler.takeHeapSnapshot');
  }
  await cdp.detach();
  expect(rateLimited, 'Unexpected HTTP 429 responses during the browser benchmark').toEqual([]);
  fs.writeFileSync(path.join(output,'metrics-'+info.repeatEachIndex+'.json'),JSON.stringify(times,null,2));
});
