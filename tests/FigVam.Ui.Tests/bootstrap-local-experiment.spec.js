const { test, expect, bearer } = require('./fixtures');
const { openMcp } = require('./synchronization-mcp');
const { randomUUID: id, createHash } = require('node:crypto');
const fs = require('node:fs/promises');
const font = require('./fixtures/bootstrap-font.json');
const variant = process.env.FIGVAM_KIT_VARIANT;
test.use({ deviceScaleFactor: 1, launchOptions: { args: ['--disable-lcd-text'] } });

test('Bootstrap 5.3.9 local FigVam native control gallery versus official CSS', async ({ context, page, server, request }, info) => {
  test.setTimeout(180_000);
  expect(['baseline','patched']).toContain(variant);
  const css = await fs.readFile(process.env.FIGVAM_BOOTSTRAP_CSS, 'utf8');
  const width=890,height=610;
  // Same gallery on both runs, independent from FigVam. Real Bootstrap CSS,
  // same uploaded font bytes and gray AA in browser/server.
  const ref = await context.newPage();
  await ref.setViewportSize({width:1400,height:950});
  await ref.setContent('<!doctype html><meta charset="utf-8"><style>'+css+'</style><style>body{margin:0;--bs-body-font-family:"'+font.name+'",sans-serif}#gallery{position:absolute;width:'+width+'px;height:'+height+'px;background:white;overflow:hidden}#gallery>*{position:absolute;margin:0}</style><main id="gallery"></main>');
  const cases=await ref.evaluate(async ({font})=>{
    for(const f of font.faces){
      const loaded=new FontFace(font.name,Uint8Array.from(atob(f.chunks.join('')),c=>c.charCodeAt(0)),{weight:String(f.weight),style:'normal'});
      document.fonts.add(await loaded.load());
    }
    await document.fonts.ready;
    const cases=[];
    const root=document.querySelector('#gallery');
    function add(tag, name, x,y,w,h, className='', text='', state='Default', group='other'){
      const el=document.createElement(tag);el.id='ref-'+cases.length;el.className=className;
      Object.assign(el.style,{left:x+'px',top:y+'px',width:w+'px',height:h+'px'});
      if(tag==='input')el.value=text;else el.textContent=text;
      if(state==='Disabled')el.disabled=true;
      root.append(el);cases.push({key:el.id,tag,name,state,group,text});return el;
    }
    add('h1','Heading',20,18,800,38,'h3','Bootstrap 5 — controls');
    const states=['Default','Hover','Pressed','Disabled'];
    for(let i=0;i<states.length;i++)add('div','State label',225+i*160,70,145,30,'text-secondary small',states[i]);
    const rows=[['btn-primary','Primary'],['btn-outline-primary','Outline primary'],['btn-outline-success','Outline success'],['btn-outline-danger','Outline danger'],['btn-secondary','Secondary']];
    for(const [row,[style,label]] of rows.entries()){
      add('div','Row label',20,110+row*61,200,30,'small',label);
      for(const [col,state] of states.entries())add('button',label+' '+state,225+col*160,104+row*61,145,38,'btn '+style,'Continue',state,style);
    }
    add('div','Field label',20,420,200,30,'small','Text field');
    add('input','Input',225,410,300,38,'form-control','Email address');
    add('div','Alignment label',20,477,200,30,'small','Start-aligned button');
    add('button','Start aligned',225,464,300,38,'btn btn-outline-secondary text-start','Account settings','Default','start-alignment');
    add('div','Alert label',20,538,200,30,'small','Alert');
    add('div','Alert',225,520,625,55,'alert alert-info','A new version is available.','Default','alert');
    return cases;
  },{font});
  // Force the actual CSS pseudostates independently for each cell.
  const cdp=await context.newCDPSession(ref);await cdp.send('DOM.enable');await cdp.send('CSS.enable');
  const dom=(await cdp.send('DOM.getDocument')).root.nodeId;
  for(const c of cases.filter(c=>c.state==='Hover'||c.state==='Pressed')){
    const {nodeId}=await cdp.send('DOM.querySelector',{nodeId:dom,selector:'#'+c.key});
    await cdp.send('CSS.forcePseudoState',{nodeId,forcedPseudoClasses:[c.state==='Hover'?'hover':'active']});
  }
  await ref.mouse.move(width+10,height+10);
  // Wait for CSS transitions to settle (the same state is sampled on both runs).
  await ref.evaluate(()=>Promise.all(document.getAnimations().map(a=>a.finished.catch(()=>{}))));
  const measured=await ref.evaluate(cases=>cases.map(c=>{
    const el=document.getElementById(c.key),b=el.getBoundingClientRect(),s=getComputedStyle(el);
    const r=document.createRange();r.selectNodeContents(el);const text=r.getBoundingClientRect();
    const color=x=>{const numbers=x.match(/[\d.]+/g).map(Number);return '#'+[...numbers.slice(0,3),Math.round((numbers[3]??1)*255)].map(n=>n.toString(16).padStart(2,'0')).join('')};
    return {...c,x:b.x,y:b.y,w:b.width,h:b.height,style:{size:parseFloat(s.fontSize),weight:Number(s.fontWeight),
      line:parseFloat(s.lineHeight)/parseFloat(s.fontSize),spacing:parseFloat(s.letterSpacing)||0,
      color:color(s.color),bg:color(s.backgroundColor),border:color(s.borderTopColor),bw:parseFloat(s.borderTopWidth),
      radius:parseFloat(s.borderTopLeftRadius),opacity:Number(s.opacity),align:s.textAlign,
      padding:[s.paddingTop,s.paddingRight,s.paddingBottom,s.paddingLeft].map(parseFloat)},textBox:{x:text.x-b.x,y:text.y-b.y,w:text.width,h:text.height}};
  }),cases);
  const reference=await ref.screenshot({clip:{x:0,y:0,width,height},scale:'css',animations:'disabled',path:info.outputPath('reference.png')});
  const referenceSha=createHash('sha256').update(reference).digest('hex');
  const documentId=id(),pageId=id(),screenId=id(),headers={Authorization:'Bearer '+bearer},base='/api/v1/documents/'+documentId;
  async function post(url,data){const res=await request.post(url,{headers,data});expect(res.ok(),await res.text()).toBeTruthy();return res.json();}
  await post('/api/v1/documents',{documentId,name:'Bootstrap local '+variant});
  await post(base+'/commands/add-page',{commandId:id(),pageId});
  await post(base+'/commands/add-screen',{commandId:id(),pageId,screenId,dimensions:{width,height}});
  await page.goto('/documents/'+documentId);
  await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
  await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  await page.locator('#screens .screen-select[data-screen-id="'+screenId+'"]').click();
  const mcp=await openMcp(page,server,90_000),familyId=id();
  for(const f of font.faces){
    const data=f.chunks.join('');expect(createHash('sha256').update(Buffer.from(data,'base64')).digest('hex')).toBe(f.sha256);
    await mcp.call('upload_asset',{contentType:'font/woff2',contentBase64:data,font:{familyId,familyName:font.name,faceId:id(),faceName:String(f.weight),weightFrom:f.weight,weightTo:f.weight,style:0}});
  }
  const created=[];
  for(const c of measured){
    const box={x:c.x,y:c.y,width:c.w,height:c.h};const s=c.style;
    const typography={fontFamily:font.name,fontSize:s.size,fontWeight:s.weight,lineHeight:s.line,letterSpacing:s.spacing,textColor:s.color};
    let kind,properties;
    if(c.tag==='button'){
      kind='Button';
      const defaultStyle=measured.find(x=>x.group===c.group&&x.state==='Default').style;
      const hover=measured.find(x=>x.group===c.group&&x.state==='Hover')?.style;
      const pressed=measured.find(x=>x.group===c.group&&x.state==='Pressed')?.style;
      // Baseline uses its best available native properties; new state text
      // fields are the only intentional schema difference.
      properties={...box,...typography,text:c.text,textColor:defaultStyle.color,backgroundColor:defaultStyle.bg,
        borderWidth:defaultStyle.bw,borderColor:defaultStyle.border,cornerRadius:defaultStyle.radius,
        mainAlignment:c.group==='start-alignment'?'Start':'Center',
        enabled:c.state!=='Disabled',disabledOpacity:c.state==='Disabled'?s.opacity:.65,
        ...(hover?{hoverBackgroundColor:hover.bg}:{}),...(pressed?{pressedBackgroundColor:pressed.bg}:{}),
        ...(variant==='patched'&&hover?{hoverTextColor:hover.color}:{}),...(variant==='patched'&&pressed?{pressedTextColor:pressed.color}:{})};
    } else if(c.tag==='input'){
      kind='TextInput';properties={...box,...typography,value:c.text,backgroundColor:s.bg,borderWidth:s.bw,borderColor:s.border,cornerRadius:s.radius,
        paddingTop:s.padding[0],paddingRight:s.padding[1],paddingBottom:s.padding[2],paddingLeft:s.padding[3]};
    } else if(c.group==='alert'){
      kind='Frame';properties={...box,backgroundColor:s.bg,borderColor:s.border,borderWidth:s.bw,cornerRadius:s.radius};
    } else {
      kind='Text';properties={...box,...typography,text:c.text};
    }
    const nodeId=(await mcp.call('create_node',{parentId:screenId,kind,name:c.name,properties})).structuredContent.nodeId;
    created.push({...c,nodeId});
    if(c.group==='alert'){
      await mcp.call('create_node',{parentId:nodeId,kind:'Text',properties:{x:s.padding[3]+s.bw,y:s.padding[0]+s.bw,width:c.w-s.padding[1]-s.padding[3]-2*s.bw,height:c.h-s.padding[0]-s.padding[2]-2*s.bw,text:c.text,...typography}});
    }
  }
  const events=created.filter(c=>c.state==='Hover'||c.state==='Pressed').map(c=>({nodeId:c.nodeId,event:'SetState',value:c.state}));
  const simulated=(await mcp.call('simulate_preview',{screenId,responseMode:'Full',events})).structuredContent;
  expect(simulated.simulationStatus).toBe('Completed');
  const session={previewSessionId:simulated.sessionId,previewSessionVersion:simulated.sessionVersion};
  const render=await mcp.call('render_screen',{screenId,...session});
  expect(render.structuredContent.fontDiagnostics??[]).toEqual([]);
  const actual=Buffer.from(render.content.find(p=>p.type==='image').data,'base64');
  await fs.writeFile(info.outputPath('figvam.png'),actual);
  const comparison=await mcp.call('compare_screen',{...session,referenceSide:'External',contentBase64:reference.toString('base64'),contentType:'image/png',includeImage:true});
  await fs.writeFile(info.outputPath('motion.png'),Buffer.from(comparison.content.find(p=>p.type==='image').data,'base64'));
  await mcp.call('manage_preview_session',{sessionId:simulated.sessionId,operation:'Close'});
  const data=await ref.evaluate(async ({a,b,w,h,cases})=>{
    async function pixels(data){const bitmap=await createImageBitmap(new Blob([Uint8Array.from(atob(data),c=>c.charCodeAt(0))],{type:'image/png'}));if(bitmap.width!==w||bitmap.height!==h)throw Error('Size mismatch');const canvas=document.createElement('canvas');canvas.width=w;canvas.height=h;const c=canvas.getContext('2d');c.drawImage(bitmap,0,0);bitmap.close();return c.getImageData(0,0,w,h).data}
    const [one,two]=await Promise.all([pixels(a),pixels(b)]);
    function diff(x,y,width,height){let exact=0,over8=0,over16=0;for(let py=y;py<y+height;py++)for(let px=x;px<x+width;px++){const i=(py*w+px)*4,d=Math.max(...[0,1,2].map(c=>Math.abs(one[i+c]-two[i+c])));if(d)exact++;if(d>8)over8++;if(d>16)over16++}return{pixels:width*height,exact,over8,over16}}
    return {full:diff(0,0,w,h),regions:cases.map(c=>({name:c.name,state:c.state,group:c.group,...diff(Math.round(c.x),Math.round(c.y),Math.round(c.w),Math.round(c.h))}))};
  },{a:reference.toString('base64'),b:actual.toString('base64'),w:width,h:height,cases:measured});
  const result={variant,browser:context.browser().version(),referenceSha,cssSha:createHash('sha256').update(css).digest('hex'),font:font.faces.map(f=>({weight:f.weight,sha256:f.sha256})),data,comparison:comparison.structuredContent,measured};
  await fs.writeFile(info.outputPath('results.json'),JSON.stringify(result,null,2));
  console.log(JSON.stringify({variant,referenceSha,data,comparison:comparison.structuredContent}));
  await ref.close();
});
