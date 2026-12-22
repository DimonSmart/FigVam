const {test,expect}=require('@playwright/test');
const {randomUUID,generateKeyPairSync,sign}=require('node:crypto');
const {spawn}=require('node:child_process');
const fs=require('node:fs');
const path=require('node:path');

test('independent users receive live cursors at different zooms and can hide them locally',async({playwright,browserName},testInfo)=>{
  test.setTimeout(60_000);
  const {privateKey,publicKey}=generateKeyPairSync('rsa',{modulusLength:2048,
    publicKeyEncoding:{type:'spki',format:'pem'},privateKeyEncoding:{type:'pkcs8',format:'pem'}});
  const issuer='https://presence-test.invalid',audience='figvam-test';
  const encode=x=>Buffer.from(JSON.stringify(x)).toString('base64url');
  function token(sub){
    const now=Math.floor(Date.now()/1000);
    const base=encode({alg:'RS256',typ:'JWT'})+'.'+encode({sub,iss:issuer,aud:audience,iat:now,exp:now+600});
    return base+'.'+sign('RSA-SHA256',Buffer.from(base),privateKey).toString('base64url');
  }
  const alice=token('alice'),bob=token('bob');
  const project=path.resolve(__dirname,'../../src/FigVam.Server');
  const configuration=process.env.FIGVAM_TEST_CONFIGURATION||'Debug';
  const server=spawn('dotnet',[path.join(project,'bin',configuration,'net10.0/FigVam.Server.dll'),'--urls','http://127.0.0.1:0'],{
    cwd:project,windowsHide:true,stdio:['ignore','pipe','pipe'],env:{...process.env,
      ASPNETCORE_ENVIRONMENT:'Testing',DOTNET_ENVIRONMENT:'Testing',Authentication__Mode:'Test',
      Authentication__LocalDevelopment__Enabled:'false',Authentication__Issuer:issuer,Authentication__Audience:audience,
      Authentication__SigningPublicKeyPem:publicKey,Storage__Directory:testInfo.outputPath('storage'),RateLimiting__ReadPermitLimit:'3000'}
  });
  const exited=new Promise(resolve=>server.once('close',resolve));
  const log=fs.createWriteStream(testInfo.outputPath('server.log'));server.stdout.pipe(log,{end:false});server.stderr.pipe(log,{end:false});
  let aBrowser,bBrowser,url;
  async function api(actor,route,method='GET',body){
    const response=await fetch(url+route,{method,headers:{Authorization:'Bearer '+actor,...(body?{'Content-Type':'application/json'}:{})},
      ...(body?{body:JSON.stringify(body)}:{})});
    expect(response.ok,method+' '+route).toBeTruthy();return response.json();
  }
  const doc=randomUUID(),pageId=randomUUID(),screen=randomUUID(),other=randomUUID(),node=randomUUID(),base='/api/v1/documents/'+doc;
  const command=(name,data)=>api(alice,base+'/commands/'+name,'POST',{commandId:randomUUID(),...data});
  const marker=(page,name)=>page.locator('.presence-marker').filter({hasText:name});
  async function open(page,actor,name){
    await page.goto(url+'/documents/'+doc);
    await page.getByLabel('Bearer-токен',{exact:true}).fill(actor);
    await page.getByRole('button',{name:'Продолжить',exact:true}).click();
    await page.locator('#screens [data-screen-id="'+screen+'"]').click();
    await expect(page.locator('#screen-boundary [data-visual-node="'+node+'"]')).toBeVisible();
    await page.locator('#actual-size').click();
    await page.locator('#document-mode-settings').click();
    await page.locator('#settings-section-collaboration').click();
    await page.locator('#presence-name').fill(name);
    await page.locator('#document-mode-editor').click();
  }
  async function point(page,x,y){
    const box=await page.locator('#screen-boundary').boundingBox();
    return {x:box.x+x*box.width/640,y:box.y+y*box.height/480};
  }
  async function move(from,to,name,x,y){
    const fromPoint=await point(from,x,y),target=await point(to,x,y);
    const start=Date.now();
    await from.mouse.move(fromPoint.x,fromPoint.y);
    // Allow CI scheduling jitter, while rejecting the former 10-second polling latency.
    await expect.poll(async()=>{
      const rect=await marker(to,name).boundingBox();
      return !!rect&&Math.abs(rect.x-target.x)<3&&Math.abs(rect.y-target.y)<3;
    },{timeout:1500,intervals:[30,50,100]}).toBeTruthy();
    return Date.now()-start;
  }
  try{
    url=await new Promise((resolve,reject)=>{
      let pending='';
      const timer=setTimeout(()=>reject(new Error('Server did not start')),30_000);
      server.stdout.on('data',chunk=>{
        pending+=chunk.toString();
        let i;
        while((i=pending.indexOf('\n'))>=0){
          const line=pending.slice(0,i);pending=pending.slice(i+1);
          try{const entry=JSON.parse(line);if(entry.EventId===14&&entry.State?.address){clearTimeout(timer);resolve(entry.State.address);}}catch{}
        }
      });
      server.once('error',error=>{clearTimeout(timer);reject(error);});
      server.once('exit',code=>{clearTimeout(timer);reject(new Error('Server exited: '+code));});
    });
    expect((await api(alice,'/api/identity')).id).toBe('alice');
    expect((await api(bob,'/api/identity')).id).toBe('bob');
    await api(alice,'/api/v1/documents','POST',{documentId:doc,name:'Live presence'});
    await api(alice,base+'/members','PUT',{memberId:'bob',role:'Editor'});
    await command('add-page',{pageId});
    for(const screenId of [screen,other])await command('add-screen',{pageId,screenId,dimensions:{width:640,height:480}});
    await command('add-node',{nodeId:node,parentId:screen,kind:'Button'});
    const before=(await api(alice,base+'/document.json')).revision;
    // Separate browser processes also work in isolated headless environments
    // whose single-process Chromium cannot keep multiple contexts alive.
    const options={...(testInfo.project.use.launchOptions||{}),headless:true};
    aBrowser=await playwright[browserName].launch(options);
    bBrowser=await playwright[browserName].launch(options);
    const a=await aBrowser.newPage({viewport:{width:1500,height:940}});
    const b=await bBrowser.newPage({viewport:{width:1440,height:900}});
    await Promise.all([open(a,alice,'Alice'),open(b,bob,'Bob')]);
    await b.locator('#zoom-in').click();
    await expect(a.locator('.presence-count')).toHaveText('2');
    await expect(b.locator('.presence-count')).toHaveText('2');
    await b.locator('#status-participants').click();
    await expect(b.locator('#settings-panel-collaboration')).toBeVisible();
    await b.locator('#document-mode-editor').click();
    await expect(b.locator('#zoom-level')).toHaveText('125%');
    const timings=[];
    for(const [x,y] of [[230,180],[310,210],[360,280]])timings.push(await move(a,b,'Alice',x,y));
    timings.push(await move(b,a,'Bob',260,320));
    console.log('Live cursor latency (ms): '+timings.join(', '));
    await expect(marker(a,'Alice')).toHaveCount(0);
    await expect(marker(b,'Bob')).toHaveCount(0);
    await b.locator('#canvas-view-trigger').click();
    const setting=b.getByRole('button',{name:'Курсоры участников',exact:true});
    await expect(setting).toHaveAttribute('aria-pressed','true');
    await setting.click();
    await expect(setting).toHaveAttribute('aria-pressed','false');
    await expect(marker(b,'Alice')).toHaveCount(0);
    await b.keyboard.press('Escape');
    await expect(b.locator('.presence-count')).toHaveText('2');
    expect(await b.evaluate(()=>localStorage.getItem('figvam.presence.showCursors'))).toBe('false');
    // Hiding incoming cursors does not hide this user from another participant.
    timings.push(await move(b,a,'Bob',270,330));
    await b.locator('#canvas-view-trigger').click();
    await setting.click();
    await expect(setting).toHaveAttribute('aria-pressed','true');
    await b.keyboard.press('Escape');
    timings.push(await move(a,b,'Alice',300,250));
    await b.locator('#screens [data-screen-id="'+other+'"]').click();
    await expect(marker(b,'Alice')).toHaveCount(0);
    await b.locator('#screens [data-screen-id="'+screen+'"]').click();
    await expect(marker(b,'Alice')).toBeVisible();
    await b.screenshot({path:testInfo.outputPath('presence-live.png')});
    expect((await api(alice,base+'/document.json')).revision).toBe(before);
  }finally{
    await aBrowser?.close();await bBrowser?.close();
    server.kill();await exited;await new Promise(resolve=>log.end(resolve));
  }
});
