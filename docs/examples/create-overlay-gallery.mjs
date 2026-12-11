import { randomUUID } from 'node:crypto';
import { pathToFileURL } from 'node:url';
import { setTimeout as delay } from 'node:timers/promises';

const n=value=>({type:'number',value}),t=value=>({type:'string',value}),e=value=>({type:'enum',value});
const rgba=([red,green,blue,alpha=255])=>({type:'color',red,green,blue,alpha});
const tok=tokenId=>({type:'token',tokenId});
const geom=(x,y,width,height)=>({x:n(x),y:n(y),width:n(width),height:n(height)});

export async function createOverlayGallery(url,bearer,fetcher=fetch){
  const documentId=randomUUID(),pageId=randomUUID(),sourcePage=randomUUID();
  const base='/api/v1/documents/'+documentId,headers={Authorization:'Bearer '+bearer,'Content-Type':'application/json'};
  let revision=0;
  async function send(path,method,data){
    for(let i=0;;i++){
      const response=await fetcher(new URL(path,url),{method,headers,body:JSON.stringify(data)});
      if(response.status===429&&i<2){await response.text();await delay((Number(response.headers.get('retry-after'))||60)*1000);continue;}
      if(!response.ok)throw Error(method+' '+path+' '+response.status+': '+await response.text());
      return response.json();
    }
  }
  async function command(name,data){
    const result=await send(base+'/commands/'+name,'POST',{commandId:randomUUID(),...data});
    revision=result.revision;return result;
  }
  async function screen(name,width,height,page=sourcePage){
    const screenId=randomUUID();await command('add-screen',{pageId:page,screenId,name,dimensions:{width,height}});return screenId;
  }
  async function add(parentId,kind,name,properties){
    const nodeId=randomUUID();await command('add-node',{nodeId,parentId,kind,name,properties});return nodeId;
  }
  async function color(name,light,dark){
    const tokenId=randomUUID();
    await command('add-token',{tokenId,name:'Overlay Gallery/'+name,type:0,values:{Light:{expression:'literal',value:rgba(light)},Dark:{expression:'literal',value:rgba(dark)}}});return tokenId;
  }
  await send('/api/v1/documents','POST',{documentId,name:'Overlay Gallery'});
  await command('add-page',{pageId,name:'Interactive gallery'});
  await command('add-page',{pageId:sourcePage,name:'Overlay content'});
  const main=await screen('Overlay Gallery',900,640,pageId);
  const surface=await color('Surface',[255,255,255],[31,41,55]);
  const background=await color('Background',[244,247,251],[15,23,42]);
  const ink=await color('Ink',[23,34,52],[241,245,249]);
  const border=await color('Border',[210,219,231],[71,85,105]);
  const accent=await color('Accent',[39,86,178],[62,111,205]);
  const backdrop=await color('Backdrop',[15,23,42,110],[0,0,0,165]);
  const frame=(parent,name,x,y,w,h,extra={})=>add(parent,'Frame',name,{...geom(x,y,w,h),layout:e('Free'),backgroundColor:tok(surface),borderColor:tok(border),borderWidth:n(1),cornerRadius:n(8),...extra});
  const label=(parent,name,value,x,y,w,h,extra={})=>add(parent,'Text',name,{...geom(x,y,w,h),text:t(value),textColor:tok(ink),fontSize:n(15),...extra});
  const button=(parent,name,x,y,w=190,h=36,extra={})=>add(parent,'Button',name,{...geom(x,y,w,h),text:t(name),backgroundColor:tok(accent),...extra});
  const scenario=(screenId,nodeId,event,actions)=>command('create-scenario',{scenario:{id:randomUUID(),screenId,nodeId,event,actions}});
  const close=(screenId,nodeId)=>scenario(screenId,nodeId,0,[{type:'closeOverlay'}]);
  const panels={},triggers={};
  async function panel(key,name,w,h,{title=name,body,closeButton=true}={}){
    const id=panels[key]=await screen(name,w,h);
    const root=await frame(id,'Surface',0,0,w,h);
    if(title)await label(root,'Heading',title,16,12,w-32,30,{fontSize:n(19),fontWeight:e('Bold')});
    if(body)await label(root,'Description',body,16,52,w-32,64);
    if(closeButton){const node=await button(root,'Close',w-106,h-48,90);await close(id,node);}
    return {id,root};
  }
  await frame(main,'Background',0,0,900,640,{backgroundColor:tok(background),cornerRadius:n(0),borderWidth:n(0)});
  await label(main,'Title','Overlay Gallery',28,18,844,42,{fontSize:n(30),fontWeight:e('Bold')});
  await label(main,'Subtitle','Ten patterns, one Preview engine. Use Escape or the provided controls to dismiss.',28,65,844,40);
  const cards=[
    ['delete','01  Delete dialog','Modal and themed backdrop'],
    ['dropdown','02  Dropdown menu','Anchored · outside click'],
    ['context','03  Context menu','Right-click to open at pointer'],
    ['popover','04  Popover','Editable interactive content'],
    ['drawer','05  Settings drawer','Right edge · full height'],
    ['sheet','06  Bottom sheet','Bottom edge · full width'],
    ['tooltip','07  Toolbar tooltip','Hover / leave · noninteractive'],
    ['nested','08  Nested popup','Popup inside a modal'],
    ['edge','09  Edge popup','Flip and shift'],
    ['scroll','10  Scrollable overlay','Constrained height']
  ];
  for(const [index,[key,title,description]] of cards.entries()){
    if(key==='edge')continue;
    const x=28+(index%2)*432,y=112+Math.floor(index/2)*94;
    const card=await frame(main,title,x,y,416,84);
    await label(card,'Description',description,12,8,392,24);
    triggers[key]=await button(card,title,12,38,235,34);
  }
  triggers.edge=await button(main,'09  Edge popup',712,588,160,36);
  const modal=await panel('delete','Delete repository',400,210,{body:'This action permanently removes the selected repository. Review your choice before continuing.',closeButton:false});
  const cancel=await button(modal.root,'Cancel',182,156,90);
  const confirm=await button(modal.root,'Delete',282,156,100,36,{backgroundColor:rgba([185,35,55])});
  await close(modal.id,cancel);await close(modal.id,confirm);

  const menu=await panel('dropdown','Dropdown menu',220,164,{title:'Actions',closeButton:false});
  for(const [i,name] of ['Edit','Duplicate','Archive'].entries())await close(menu.id,await button(menu.root,name,12,44+i*38,196,32));
  const context=await panel('context','Context menu',210,140,{title:'Context actions',closeButton:false});
  for(const [i,name] of ['Copy','Inspect'].entries())await close(context.id,await button(context.root,name,12,46+i*40,186,34));
  const popover=await panel('popover','Edit profile',300,210,{body:'Change a temporary demonstration value.'});
  const input=await add(popover.root,'TextInput','Display name',{...geom(16,105,268,36),placeholder:t('Display name'),value:t('Demo')});
  const drawer=await panel('drawer','Settings drawer',320,640,{body:'Preferences remain interactive inside the drawer.'});
  await add(drawer.root,'Switch','Notifications',{...geom(16,120,240,40),text:t('Notifications')});
  await add(drawer.root,'Checkbox','Show details',{...geom(16,180,240,40),text:t('Show details')});
  const sheet=await panel('sheet','Bottom sheet',900,210,{body:'Choose an action from this edge-attached surface.',closeButton:false});
  await close(sheet.id,await button(sheet.root,'Continue',16,150,180));
  const tip=await panel('tooltip','Toolbar tooltip',230,56,{title:'Keyboard shortcuts',closeButton:false});
  const nested=await panel('nested','Nested modal',420,230,{body:'The popup must not unlock the original screen.'});
  const nestedTrigger=await button(nested.root,'Open nested menu',16,118,180);
  const nestedScroll=await frame(nested.root,'Nested scroll viewport',212,50,192,132,{overflow:e('ScrollVertical'),cornerRadius:n(0)});
  const nestedSelect=await add(nestedScroll,'Select','Nested select',{...geom(8,150,170,36),
    options:t('first=First\nsecond=Second\nthird=Third'),value:t('second')});
  await label(nestedScroll,'Scroll extent','End of list',8,290,170,30);
  const child=await panel('child','Nested popup',190,100,{title:'Nested actions',closeButton:false});
  await close(child.id,await button(child.root,'Done',14,52,162));
  const edge=await panel('edge','Edge popup',250,150,{body:'This surface flips above the anchor and shifts left.'});
  const scroll=await panel('scroll','Scrollable overlay',360,260,{closeButton:false});
  const scrollContainer=await frame(scroll.root,'Scrollable list',12,48,336,152,{overflow:e('ScrollVertical'),cornerRadius:n(0)});
  for(let i=0;i<8;i++)await label(scrollContainer,'Row '+(i+1),'Scrollable item '+(i+1),8,i*38,300,32);
  await close(scroll.id,await button(scroll.root,'Close',250,212,90));
  const open=(screenId,nodeId,event,content,configuration)=>scenario(screenId,nodeId,event,[{type:'openOverlay',screenId:content,configuration}]);
  const anchored={modal:false,placementMode:2,placement:4,overflowStrategy:3,outsideClickPolicy:1};
  const modalConfig={modal:true,backdropTokenId:backdrop,outsideClickPolicy:1};
  await open(main,triggers.delete,0,modal.id,modalConfig);
  await open(main,triggers.dropdown,0,menu.id,anchored);
  await open(main,triggers.context,6,context.id,{modal:false,placementMode:3,placement:4,useEventPoint:true,outsideClickPolicy:1});
  await open(main,triggers.popover,0,popover.id,{...anchored,outsideClickPolicy:2});
  await open(main,triggers.drawer,0,drawer.id,{...modalConfig,placementMode:1,placement:11,heightMode:2});
  await open(main,triggers.sheet,0,sheet.id,{...modalConfig,placementMode:1,placement:5,widthMode:2});
  await open(main,triggers.tooltip,2,tip.id,{...anchored,placement:1,interactive:false,dismissOnAnchorLeave:true,dismissOnEscape:false,outsideClickPolicy:0});
  await open(main,triggers.nested,0,nested.id,modalConfig);
  await open(nested.id,nestedTrigger,0,child.id,anchored);
  await open(main,triggers.edge,0,edge.id,anchored);
  await open(main,triggers.scroll,0,scroll.id,{...modalConfig,maxHeight:260});
  return {documentId,revision,main,panels,triggers,controls:{cancel,confirm,input,nestedTrigger,nestedScroll,nestedSelect,scrollContainer},backdrop};
}
if(process.argv[1]&&import.meta.url===pathToFileURL(process.argv[1]).href){
  const url=process.env.FIGVAM_URL,bearer=process.env.FIGVAM_TOKEN;
  if(!url||!bearer)throw Error('Set FIGVAM_URL and FIGVAM_TOKEN.');
  console.log(JSON.stringify(await createOverlayGallery(url,bearer),null,2));
}
