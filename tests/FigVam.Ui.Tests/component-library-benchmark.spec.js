const { test, expect, bearer } = require('./fixtures');
const { show } = require('./ui-panels');
const { randomUUID } = require('node:crypto');
const { performance } = require('node:perf_hooks');
const os = require('node:os');

const headers={Authorization:`Bearer ${bearer}`};
const n=value=>({type:'number',value});
const color=(red,green,blue)=>({type:'color',red,green,blue,alpha:255});
async function fixture(request,count){
  const donor=randomUUID(),pageId=randomUUID(),screenId=randomUUID(),sourceScreen=randomUUID(),probe=randomUUID(),root=randomUUID(),definition=randomUUID();
  const base='/api/v1/documents/'+donor;
  async function command(name,data){
    const res=await request.post(base+'/commands/'+name,{headers,data:{commandId:randomUUID(),...data}});
    expect(res.ok(),await res.text()).toBeTruthy();return res.json();
  }
  expect((await request.post('/api/v1/documents',{headers,data:{documentId:donor,name:'Library seed'}})).ok()).toBeTruthy();
  await command('add-page',{pageId});
  await command('add-screen',{pageId,screenId,name:'Independent screen',dimensions:{width:800,height:600}});
  await command('add-screen',{pageId,screenId:sourceScreen,name:'Source definitions',dimensions:{width:800,height:600}});
  await command('add-node',{nodeId:probe,parentId:screenId,kind:'Frame',name:'Independent',properties:{width:n(100),height:n(30),backgroundColor:color(40,100,160)}});
  await command('add-node',{nodeId:root,parentId:sourceScreen,kind:'Frame',name:'Sample',properties:{width:n(120),height:n(40),backgroundColor:color(40,100,160)}});
  await command('add-component-definition',{componentId:definition,rootNodeId:root,name:'Sample',description:''});
  const exported=await request.get(base+'/document.json',{headers});expect(exported.ok(),await exported.text()).toBeTruthy();
  const data=await exported.json(),doc=data.document,source=doc.nodes.find(x=>x.id===root),def=doc.componentDefinitions.find(x=>x.id===definition);
  doc.id=randomUUID();doc.name='Component library '+count;
  doc.nodes=doc.nodes.filter(x=>x.id!==root);
  doc.componentDefinitions=[];
  const childIds=[];
  for(let i=0;i<count;i++){
    const id=randomUUID(),componentId=randomUUID(),name='Sample '+String(i).padStart(4,'0');
    doc.nodes.push({...source,id,name});childIds.push(id);
    doc.componentDefinitions.push({...def,id:componentId,rootNodeId:id,name});
  }
  doc.screens.find(s=>s.id===sourceScreen).childIds=childIds;
  const imported=await request.post('/api/v1/documents/import/document.json',{headers,data});
  expect(imported.ok(),await imported.text()).toBeTruthy();
  return {id:doc.id,probe,root:childIds[0],component:doc.componentDefinitions[0].id};
}

for(const count of [10,100,500])test('real library benchmark: '+count,async({page,request,browser},testInfo)=>{
  test.setTimeout(180000);
  const doc=await fixture(request,count),base='/api/v1/documents/'+doc.id;
  const events=[];let active=0,networkPeak=0;const tracked=new Set();
  // Playwright's requestfailed event can arrive after the next fetch starts:
  // cancelled requests are no longer live in the application's work queue.
  // Measure that limit inside the browser, through JSON consumption or abort,
  // and retain the independent network-event peak as a diagnostic.
  await page.addInitScript(base=>{
    const fetch=window.fetch.bind(window),live=new Set();
    const metrics=window.__componentVisualRequests={started:0,peak:0};
    window.fetch=async(input,init)=>{
      const url=new URL(input instanceof Request?input.url:input,location.href);
      if(!url.pathname.startsWith(base+'/')||!url.pathname.endsWith('/visual'))
        return fetch(input,init);
      const signal=init?.signal??(input instanceof Request?input.signal:undefined),entry={};
      const finish=()=>{live.delete(entry);signal?.removeEventListener('abort',finish);};
      if(!signal?.aborted){
        live.add(entry);metrics.started++;metrics.peak=Math.max(metrics.peak,live.size);
        signal?.addEventListener('abort',finish,{once:true});
      }
      try{
        const response=await fetch(input,init),json=response.json.bind(response);
        response.json=async()=>{try{return await json();}finally{finish();}};
        if(response.status===401)finish();
        return response;
      }catch(error){finish();throw error;}
    };
  },base);
  page.on('request',req=>{
    if(!req.url().includes(base+'/'))return;
    const url=new URL(req.url()),visual=url.pathname.endsWith('/visual');
    events.push({path:url.pathname,revision:url.searchParams.get('revision'),visual});
    if(visual){tracked.add(req);active++;networkPeak=Math.max(networkPeak,active);}
  });
  const done=req=>{if(tracked.delete(req))active--;};
  page.on('requestfinished',done);page.on('requestfailed',done);
  await page.goto('/documents/'+doc.id);await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  await expect(page.locator('#screen-boundary [data-visual-node="'+doc.probe+'"]')).toBeVisible({timeout:30000});
  const previewSurface=page.locator('#component-detail .component-visual-large [data-visual-node] > .visual-surface');
  const result={count,browser:browser.version(),platform:process.platform,cpu:os.cpus()[0]?.model,ram:os.totalmem(),viewport:page.viewportSize()};
  const phase=async(name,action)=>{
    const start=performance.now(),index=events.length;await action();
    result[name]={ms:Math.round(performance.now()-start),requests:events.length-index,visualRequests:events.slice(index).filter(e=>e.visual).length};
  };
  await phase('list',async()=>{await show(page,'components');await expect(page.locator('#components-status')).toContainText(String(count),{timeout:30000});});
  await phase('firstThumbnail',()=>expect(page.locator('#components-list .component-visual-host [data-visual-node]').first()).toBeVisible({timeout:30000}));
  await phase('selectedPreview',async()=>{
    await page.getByRole('button',{name:'Sample 0000',exact:true}).click();
    await expect(previewSurface).toBeVisible({timeout:30000});
    await expect(previewSurface).toHaveCSS('background-color','rgb(40, 100, 160)',{timeout:30000});
  });
  const list=page.locator('#components-list');
  await phase('rapidScroll',async()=>{for(let i=0;i<5;i++){await list.evaluate(el=>el.scrollTop=el.scrollHeight);await list.evaluate(el=>el.scrollTop=0);}});
  await phase('grid',async()=>{await page.getByRole('button',{name:'Сетка компонентов'}).click();await expect(page.locator('.component-items-grid').first()).toBeVisible();await page.getByRole('button',{name:'Список компонентов'}).click();});
  const change=async(nodeId,red)=>{
    const currentRevision=Number((await page.locator('#revision').textContent()).match(/\d+$/)[0]);
    const response=page.waitForResponse(r=>{
      const url=new URL(r.url());
      return url.pathname===base+'/components/catalog'&&Number(url.searchParams.get('revision'))>currentRevision&&r.ok();
    });
    const res=await request.post(base+'/commands/set-node-properties',{headers,data:{commandId:randomUUID(),nodeId,properties:{backgroundColor:color(red,100,160)}}});
    expect(res.ok(),await res.text()).toBeTruthy();const {revision}=await res.json();
    await expect(page.locator('#revision')).toContainText(String(revision),{timeout:30000});
    await response;
    await expect(list).toHaveAttribute('aria-busy','false',{timeout:30000});
    await expect(previewSurface).toBeVisible({timeout:30000});
    const expectedRed=nodeId===doc.root?red:40;
    await expect(previewSurface).toHaveCSS('background-color','rgb('+expectedRed+', 100, 160)',{timeout:30000});
  };
  await phase('independentChange',()=>change(doc.probe,70));
  await phase('componentChange',()=>change(doc.root,90));
  const cdp=await page.context().newCDPSession(page);
  result.heap=await cdp.send('Runtime.getHeapUsage');result.dom=await cdp.send('Memory.getDOMCounters');await cdp.detach();
  result.totalRequests=events.length;result.visualRequests=events.filter(e=>e.visual).length;result.peakNetworkVisualRequests=networkPeak;
  const visualMetrics=await page.evaluate(()=>window.__componentVisualRequests);
  result.peakVisualRequests=visualMetrics.peak;
  await testInfo.attach('component-library-'+count+'.json',{body:JSON.stringify(result,null,2),contentType:'application/json'});
  console.log('COMPONENT_VISUAL_BENCHMARK '+JSON.stringify(result));
  expect(visualMetrics.started).toBeGreaterThan(0);
  expect(result.peakVisualRequests).toBeLessThanOrEqual(2);
  await expect(page.locator('#screen-boundary [data-visual-node="'+doc.probe+'"]')).toBeVisible();
});
