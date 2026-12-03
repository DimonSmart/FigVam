import { randomUUID } from 'node:crypto';
import { pathToFileURL } from 'node:url';
import { setTimeout as delay } from 'node:timers/promises';

const number = value => ({ type: 'number', value });
const text = value => ({ type: 'string', value });
const option = value => ({ type: 'enum', value });
const flag = value => ({ type: 'boolean', value });
const token = tokenId => ({ type: 'token', tokenId });
const componentToken = tokenId => ({ valueType: 'token', tokenId });
const componentText = value => ({ valueType: 'text', value });
const componentBool = value => ({ valueType: 'bool', value });
const rgba = (red, green, blue, alpha = 255) => ({ type: 'color', red, green, blue, alpha });
const geometry = (x, y, width, height) => ({ x: number(x), y: number(y), width: number(width), height: number(height) });
const pad = n => Object.fromEntries(['Top','Right','Bottom','Left'].map(side => ['padding'+side, number(n)]));

export async function createTabGallery(baseUrl, bearer, fetcher = fetch) {
  const documentId = randomUUID(), pageId = randomUUID(), libraryPage = randomUUID(), libraryScreen = randomUUID();
  const base = new URL('/api/v1/documents/' + documentId, baseUrl);
  const headers = { Authorization: 'Bearer '+bearer, 'Content-Type': 'application/json' };
  let revision = 0;
  async function send(path, method, data) {
    const options = { method, headers, ...(data === undefined ? {} : {body: JSON.stringify(data)}) };
    // A gallery uses more than the ordinary per-minute write allowance.
    // Retry only rate-limit responses; reuse the same idempotency key.
    for(let attempt=0;;attempt++){
      const response = await fetcher(new URL(path, baseUrl), options);
      if(response.status===429&&attempt<2){
        await response.text();
        const seconds=Number(response.headers.get('retry-after'));
        await delay((seconds>0?seconds:60)*1000);
        continue;
      }
      if (!response.ok) throw new Error(method+' '+path+' '+response.status+': '+await response.text());
      return response.json();
    }
  }
  async function command(name, data) {
    const result = await send(base.pathname+'/commands/'+name,'POST',{commandId:randomUUID(),...data});
    revision = result.revision;
    return result;
  }
  async function readNode(id, fields = 'kind,properties,name,childCount,tabControl') {
    const data = await send(base.pathname+'/nodes/'+id+'?fields='+fields,'GET');
    return data.items[0];
  }
  async function addNode(parentId, kind, name, properties) {
    const nodeId = randomUUID();
    await command('add-node',{nodeId,parentId,kind,name,properties});
    return nodeId;
  }
  async function setNodeProperties(nodeId, properties) {
    await command('set-node-properties',{nodeId,properties,expectedRevision:revision});
  }
  async function color(name, light, dark) {
    const tokenId = randomUUID();
    await command('add-token',{tokenId,name,type:0,values:{Light:{expression:'literal',value:rgba(...light)},Dark:{expression:'literal',value:rgba(...dark)}}});
    return tokenId;
  }
  await send('/api/v1/documents','POST',{documentId,name:'TabControl — Custom Template Gallery'});
  await command('add-page',{pageId,name:'Tab gallery'});
  await command('add-page',{pageId:libraryPage,name:'Gallery templates'});
  await command('add-screen',{pageId:libraryPage,screenId:libraryScreen,name:'Custom header source components',dimensions:{width:1000,height:840}});
  const ink = await color('Gallery/Ink',[27,40,58],[224,231,242]);
  const muted = await color('Gallery/Muted',[93,110,133],[148,163,184]);
  const surface = await color('Gallery/Surface',[249,250,252],[20,29,44]);
  const normal = await color('Gallery/Normal',[235,240,247],[38,49,67]);
  const accent = await color('Gallery/Accent',[40,87,180],[122,168,250]);
  const selectedInk = await color('Gallery/Selected ink',[255,255,255],[12,24,46]);
  const hover = await color('Gallery/Hover',[218,230,249],[59,77,105]);

  const cases = [
    {name:'Material Tabs', titles:['Explore','Favorites','Recent'], layout:'Vertical', width:160, height:50, radius:0, underline:true, placement:0, size:56},
    {name:'Segmented Control', titles:['Day','Week','Month'], layout:'Horizontal', width:150, height:38, radius:19, placement:0, size:52},
    {name:'IDE Tabs', titles:['Program.cs','Settings.json','README.md'], layout:'Horizontal', width:175, height:40, radius:4, icon:true, dot:true, placement:0, size:48},
    {name:'Vertical Navigation', titles:['Overview','Analytics','Account'], layout:'Horizontal', width:165, height:46, radius:8, icon:true, placement:2, size:184},
    {name:'Dashboard Tabs', titles:['Revenue','Orders','Customers'], layout:'Vertical', width:175, height:80, radius:10, count:true, placement:0, size:90},
    {name:'Mobile Navigation', titles:['Home','Search','Profile'], layout:'Vertical', width:110, height:68, radius:8, icon:true, placement:1, size:80, fill:true},
    {name:'Nested Tabs', titles:['Workspace','History','Settings'], layout:'Horizontal', width:155, height:42, radius:6, placement:0, size:50, nested:true}
  ];
  const screens=[];
  for (const [index, example] of cases.entries()) {
    const {name,titles,layout,width,height,radius,placement,size}=example;
    const root=await addNode(libraryScreen,'Frame',name+' header',{
      ...geometry(24,24+index*108,width,height), layout:option(layout), cornerRadius:number(radius),
      mainAlignment:option('Center'), crossAlignment:option('Center'), gap:number(4),...pad(5),
      backgroundColor:token(normal), ...(example.fill?{widthMode:option('Fill')}: {})
    });
    let iconId, dotId, countId;
    if(example.icon) iconId=await addNode(root,'Icon','Tab icon',{width:number(19),height:number(19),iconName:text('circle'),strokeColor:token(ink)});
    const label=await addNode(root,'Text','Title',{widthMode:option('Content'),heightMode:option('Content'),fontSize:number(14),wrap:flag(false),textColor:token(ink),text:text('Tab')});
    if(example.underline) dotId=await addNode(root,'Frame','Selection underline',{widthMode:option('Fill'),height:number(3),backgroundColor:token(accent),visible:flag(false)});
    if(example.dot) dotId=await addNode(root,'Ellipse','Unsaved marker',{width:number(7),height:number(7),backgroundColor:token(accent),visible:flag(false)});
    if(example.count) countId=await addNode(root,'Text','Counter',{widthMode:option('Content'),heightMode:option('Content'),fontSize:number(22),fontWeight:option('Bold'),textColor:token(ink),text:text('0')});
    const definitionId=randomUUID();
    await command('add-component-definition',{componentId:definitionId,rootNodeId:root,name:name+' Header',description:'Ordinary FigVam nodes; reusable TabControl header'});
    async function parameter(name,type,defaultValue,nodeId,property,extra={}) {
      const parameterId=randomUUID();
      await command('add-component-parameter',{definitionId,parameterId,name,type,defaultValue,nodeId,property,...extra});
      return parameterId;
    }
    const title=await parameter('Title',0,componentText('Tab'),label,'text');
    const fill=await parameter('Fill',4,componentToken(normal),root,'backgroundColor',{tokenType:0});
    const foreground=await parameter('Foreground',4,componentToken(ink),label,'textColor',{tokenType:0});
    const iconParameter=iconId?await parameter('Icon',0,componentText('circle'),iconId,'iconName'):null;
    const iconColor=iconId?await parameter('Icon color',4,componentToken(ink),iconId,'strokeColor',{tokenType:0}):null;
    const marker=dotId?await parameter(example.underline?'Selected':'Unsaved',2,componentBool(false),dotId,'visible'):null;
    const count=countId?await parameter('Count',0,componentText('0'),countId,'text'):null;
    const countColor=countId?await parameter('Count color',4,componentToken(ink),countId,'textColor',{tokenType:0}):null;
    async function variant(name,kind,state,parameterChanges) {
      const variantId=randomUUID();
      await command('add-component-variant',{definitionId,variantId,name,kind,baseVariantId:null,parameterChanges});
      return {state,variantId};
    }
    const selectedColors={ [fill]:componentToken(accent),[foreground]:componentToken(selectedInk),
      ...(iconColor?{[iconColor]:componentToken(selectedInk)}:{}),...(countColor?{[countColor]:componentToken(selectedInk)}:{}) };
    const mutedColors={ [foreground]:componentToken(muted),...(iconColor?{[iconColor]:componentToken(muted)}:{}) };
    const stateVariants=[
      await variant('Default',0,0,{}),
      await variant('Hover',1,1,{[fill]:componentToken(hover)}),
      await variant('Selected',3,8,example.underline?{[foreground]:componentToken(accent)}:selectedColors),
      await variant('Disabled',2,16,mutedColors)
    ];
    const headerTemplate={definitionId,contextBindings:{[title]:'Title',...(example.underline?{[marker]:'Selected'}:{})},stateVariants};
    const screenId=randomUUID();
    await command('add-screen',{pageId,screenId,name,dimensions:{width:820,height:520}});
    await addNode(screenId,'Frame','Background',{...geometry(0,0,820,520),backgroundColor:token(surface)});
    await addNode(screenId,'Text','Heading',{...geometry(24,18,760,40),fontSize:number(26),fontWeight:option('Bold'),text:text(name),textColor:token(ink)});
    const control=await addNode(screenId,'TabControl',name,{...geometry(24,74,772,410),headerSize:number(size),headerGap:number(5),headerPaddingLeft:number(4),headerPaddingRight:number(4),headerPaddingTop:number(4),headerPaddingBottom:number(4),headerAlignment:option('Start'),borderColor:token(normal),borderWidth:number(1),cornerRadius:number(9)});
    const config=(await readNode(control)).tabControl;
    const tabs=config.tabs.map((tab,i)=>({...tab,title:titles[i],headerParameters:{
      ...(iconParameter?{[iconParameter]:componentText(['house','search','user'][i])}:{}),
      ...(example.dot?{[marker]:componentBool(i===1)}:{}),
      ...(count?{[count]:componentText(['$42k','1,284','836'][i])}:{})
    }}));
    await command('edit-nodes',{expectedRevision:revision,operations:[{action:'set-tab-control',nodeId:control,tabControl:{...config,placement,tabs,headerTemplate}}]});
    for (const [i,tab] of tabs.entries()) {
      const contents=await send(base.pathname+'/children/'+tab.contentNodeId+'?fields=kind,properties','GET');
      const old=contents.items.find(n=>n.kind==='Text');
      if(old)await setNodeProperties(old.id,{text:text(titles[i]+' content'),fontSize:number(20),fontWeight:option('Bold'),textColor:token(ink)});
      if(example.nested&&i===0)await addNode(tab.contentNodeId,'TabControl','Nested editor',{...geometry(20,66,680,246),headerSize:number(48)});
      else {
        await addNode(tab.contentNodeId,'Text','Description',{...geometry(20,66,440,48),text:text('Independent content for '+titles[i]+'. Select another tab to switch panels.'),textColor:token(muted)});
        await addNode(tab.contentNodeId,'TextInput','Persistent demo input',{...geometry(20,128,220,38),placeholder:text('Type something, switch tabs, return')});
      }
    }
    screens.push({name,screenId,controlId:control,tabs:tabs.map(t=>t.contentNodeId)});
  }
  return {documentId,revision,screens};
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  const url=process.env.FIGVAM_URL, bearer=process.env.FIGVAM_TOKEN;
  if(!url||!bearer)throw new Error('Set FIGVAM_URL and FIGVAM_TOKEN before running the gallery creator.');
  console.log(JSON.stringify(await createTabGallery(url,bearer),null,2));
}
