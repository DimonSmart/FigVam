import { randomUUID } from 'node:crypto';
import { pathToFileURL } from 'node:url';
import { setTimeout as delay } from 'node:timers/promises';

const prop=name=>({type:'property',name});
const field=(name,expectedType='String')=>({path:[prop(name)],operation:'Value',expectedType});
const item=(name,expectedType='String')=>({type:'itemValue',binding:field(name,expectedType),parent:false});
const variable=id=>({type:'variable',variableId:id});
const control=nodeId=>({type:'controlValue',nodeId});
const literal=(type,value)=>({type:'literal',value:{type,[type.toLowerCase()]:value}});
const collectionState=(repeaterId,field,extra={})=>({type:'collectionState',repeaterId,field,...extra});
const collectionAction=(repeaterId,operation,extra={})=>({type:'collectionAction',repeaterId,operation,...extra});
const geom=(x,y,width,height)=>({x,y,width,height,widthMode:'Fixed',heightMode:'Fixed'});
const panel={backgroundColor:'#F7F9FC',borderColor:'#CBD5E1',borderWidth:1,cornerRadius:6};
const titleProps={fontSize:24,fontWeight:'Bold',textColor:'#172033'};
const commonRow={layout:'Horizontal',gap:12,paddingLeft:12,paddingRight:12,crossAlignment:'Center',...panel};

async function connection(url,bearer,documentId){
  const headers={Authorization:'Bearer '+bearer,'Content-Type':'application/json'};
  async function send(path,method,body){
    const res=await fetch(new URL(path,url),{method,headers,...(body===undefined?{}:{body:JSON.stringify(body)})});
    if(!res.ok)throw Error(method+' '+path+' '+res.status+': '+await res.text());
    return res.json();
  }
  await send('/api/v1/documents','POST',{documentId,name:'Collection & Complex UI Gallery'});
  const access=await send('/api/v1/documents/'+documentId+'/mcp-access','POST');
  const endpoint=new URL(access.endpoint);
  // Never send a locally supplied bearer or grant to a different origin.
  if(endpoint.origin!==new URL(url).origin)throw Error('Expected the direct MCP endpoint on the supplied server.');
  let protocolVersion,session,nextId=0;
  async function rpc(method,params,notification=false){
    const id=notification?undefined:++nextId;
    const body=JSON.stringify({jsonrpc:'2.0',id,method,params});
    for(let attempt=0;;attempt++){
      const res=await fetch(endpoint,{method:'POST',redirect:'error',signal:AbortSignal.timeout(90000),headers:{
        Authorization:'Bearer '+access.token,Accept:'application/json, text/event-stream','Content-Type':'application/json',
        ...(protocolVersion?{'MCP-Protocol-Version':protocolVersion}:{}),...(session?{'Mcp-Session-Id':session}:{})
      },body});
      const raw=await res.text();
      if(res.status===429&&attempt<2){await delay((Number(res.headers.get('retry-after'))||60)*1000);continue;}
      if(!res.ok)throw Error('MCP '+method+' HTTP '+res.status+': '+raw);
      session=res.headers.get('mcp-session-id')??session;
      if(notification)return;
      const response=res.headers.get('content-type')?.startsWith('text/event-stream')?
        raw.split(/\r?\n\r?\n/).flatMap(event=>{
          const data=event.split(/\r?\n/).filter(line=>line.startsWith('data:')).map(line=>line.slice(5).trimStart());
          return data.length?[JSON.parse(data.join('\n'))]:[];
        }).find(message=>message.id===id):JSON.parse(raw);
      if(response?.id!==id||response.error||!response.result||response.result.isError)throw Error('MCP '+method+': '+JSON.stringify(response?.error??response?.result?.structuredContent??response));
      return response.result;
    }
  }
  const initialized=await rpc('initialize',{protocolVersion:'2025-11-25',capabilities:{},clientInfo:{name:'FigVam collections gallery',version:'1'}});
  protocolVersion=initialized.protocolVersion;
  if(!protocolVersion)throw Error('MCP protocol negotiation failed');
  await rpc('notifications/initialized',{},true);
  return {call:(name,args={})=>rpc('tools/call',{name,arguments:args})};
}

// Every document mutation after the initial document/grant bootstrap uses MCP.
// One authored template per collection; the fixture is the only source of record multiplicity.
export async function authorCollectionsGallery(mcp){
  let revision=(await mcp.call('get_document')).structuredContent.revision;
  let operations=[];
  function op(command,args){operations.push({id:'step'+operations.length,command,arguments:args});}
  async function flush(){
    if(!operations.length)return;
    const result=(await mcp.call('execute_batch',{expectedRevision:revision,operations})).structuredContent;
    if(!result||!Number.isSafeInteger(result.revision)||result.revision!==revision+1)throw Error('Unexpected batch result: '+JSON.stringify(result));
    revision=result.revision;operations=[];
  }
  const pageId=randomUUID();op('create_page',{pageId,name:'Collections & Complex UI'});
  const screens={},owners={},templates={},controls={};
  function screen(key,name,width=960,height=640){
    const screenId=randomUUID();screens[key]=screenId;op('create_screen',{pageId,screenId,name,width,height});return screenId;
  }
  function node(parentId,kind,name,properties={}){
    const nodeId=randomUUID();op('create_node',{parentId,nodeId,kind,name,properties});return nodeId;
  }
  function frame(parent,name,x,y,w,h,properties={}){
    return node(parent,'Frame',name,{...geom(x,y,w,h),...properties});
  }
  function text(parent,name,value,width=200,height=32,properties={}){
    return node(parent,'Text',name,{...geom(0,0,width,height),text:value,fontSize:14,...properties});
  }
  function heading(parent,name){return text(parent,'Screen title',name,900,42,{x:24,y:12,...titleProps});}
  function dataset(name,rows){
    const datasetId=randomUUID();op('create_dataset',{datasetId,name,fixtureJson:JSON.stringify({rows})});return datasetId;
  }
  function repeater(owner,datasetId,template,empty,bindings,view=null,useParentItem=false,array='rows'){
    op('set_repeater',{nodeId:owner,repeater:{datasetId,items:field(array,'Array'),templateNodeId:template,emptyViewNodeId:empty,
      itemKey:'id',bindings:bindings.map(([nodeId,property,name,expectedType])=>({nodeId,property,binding:field(name,expectedType)})),view,useParentItem}});
  }
  function binding(nodeId,property,expression){op('set_property_binding',{nodeId,property,expression});}
  function scenario(screenId,nodeId,actions,event='Click'){op('create_scenario',{screenId,nodeId,event,actions});}
  function collection(key,parent,x,y,w,h,layout='Vertical',extra={}){
    const owner=frame(parent,key+' collection',x,y,w,h,{layout,gap:8,...extra});owners[key]=owner;return owner;
  }
  function row(key,owner,w,h,properties={}){
    const id=frame(owner,key+' record template',0,0,w,h,properties);templates[key]=id;return id;
  }
  function empty(owner,w=500){return text(owner,'Empty view','No matching records',w,44,{textColor:'#667085'});}

  // 1. DataGrid: common column header + keyed, editable rows + one shared overlay.
  const grid=screen('grid','Users DataGrid');heading(grid,'Users DataGrid');
  const gridData=dataset('Users',[
    {id:101,name:'Alice Rivera',email:'alice@example.test',role:'Admin',active:true},
    {id:102,name:'Bob Martin',email:'bob@example.test',role:'Editor',active:true},
    {id:103,name:'Carla Vega',email:'carla@example.test',role:'Viewer',active:false},
    {id:104,name:'Daniel Soto',email:'daniel@example.test',role:'Editor',active:true}
  ]);
  const search=node(grid,'TextInput','Search users',{...geom(24,62,360,38),placeholder:'Search users'});
  const activeOnly=node(grid,'Switch','Active only',{...geom(400,62,180,38),text:'Active only'});
  const activeFilter=randomUUID();
  op('create_variable',{variable:{id:activeFilter,name:'activeUsersOnly',type:'Boolean',initialValue:{type:'Boolean',boolean:false}}});
  const header=frame(grid,'Column headers',24,110,900,40,{...commonRow,backgroundColor:'#E2E8F0'});
  const all=node(header,'Checkbox','Select page',{width:36,height:32,allowIndeterminate:true});
  const sortName=node(header,'Button','Sort by name',{width:150,height:32,text:'Name'});
  for(const [name,w] of [['Email',220],['Role',108],['Active',88],['Action',100]])text(header,name,name,w,28,{fontWeight:'Bold'});
  const gridOwner=collection('grid',grid,24,158,900,340);
  const gridRow=row('grid',gridOwner,900,64,commonRow);
  const check=node(gridRow,'Checkbox','Select record',{width:36,height:32});
  const name=text(gridRow,'User name','Name',150),email=text(gridRow,'Email','Email',220),role=text(gridRow,'Role','Role',108);
  const active=node(gridRow,'Checkbox','Active',{width:88,height:32,text:'Active'});
  const edit=node(gridRow,'Button','Edit user',{width:100,height:34,text:'Edit'});
  const previous=node(grid,'Button','Previous page',{...geom(700,520,100,36),text:'Previous'});
  const next=node(grid,'Button','Next page',{...geom(812,520,100,36),text:'Next'});
  const pageSize=node(grid,'NumericInput','Rows per page',{...geom(500,520,120,36),minimum:1,maximum:10,value:3});
  const pageLabel=text(grid,'Page number','',150,36,{x:630,y:568});
  const counter=text(grid,'Selection count','',350,36,{x:24,y:520});
  const clear=node(grid,'Button','Clear selection',{...geom(24,568,160,36),text:'Clear selection'});
  controls.grid={name,email,role,active,edit,search,activeOnly,all,check,sortName,previous,next,pageSize,counter,clear,pageLabel};
  repeater(gridOwner,gridData,gridRow,empty(gridOwner,900),[[name,'text','name'],[email,'text','email'],[role,'text','role'],[active,'checked','active','Boolean']],
    {searchFields:[field('name'),field('email')],sort:[{binding:field('name')}],pageSize:3,selection:'Multiple',
      filter:{type:'binary',operation:'Or',left:{type:'unary',operation:'Not',operand:variable(activeFilter)},right:item('active','Boolean')}});
  const state=(field,extra={})=>collectionState(gridOwner,field,extra);
  const act=(operation,extra={})=>collectionAction(gridOwner,operation,extra);
  const eventValue={type:'eventValue'};
  scenario(grid,search,[act('SetSearch',{expression:eventValue})],'Change');
  scenario(grid,activeOnly,[{type:'setVariable',variableId:activeFilter,expression:eventValue},act('SetPage',{expression:literal('Number',0)})],'Change');
  scenario(grid,previous,[act('PreviousPage')]);scenario(grid,next,[act('NextPage')]);
  scenario(grid,pageSize,[act('SetPageSize',{expression:eventValue})],'Change');
  scenario(grid,check,[act('ToggleItem')],'Change');
  scenario(grid,clear,[act('ClearSelection',{scope:'All'})]);
  scenario(grid,all,[{type:'if',condition:state('IsAllSelected',{scope:'VisiblePage'}),
    thenActions:[act('ClearSelection',{scope:'VisiblePage'})],elseActions:[act('SelectAll',{scope:'VisiblePage'})]}],'Change');
  const direction=state('SortDirection',{sortField:field('name')});
  scenario(grid,sortName,[{type:'if',condition:{type:'binary',operation:'Equal',left:direction,right:literal('String','Ascending')},
    thenActions:[act('SetSort',{sort:[{binding:field('name'),descending:true}]})],elseActions:[act('SetSort',{sort:[{binding:field('name')} ]})]}]);
  binding(check,'checked',state('IsItemSelected'));
  binding(all,'checked',state('IsAllSelected',{scope:'VisiblePage'}));binding(all,'indeterminate',state('IsPartiallySelected',{scope:'VisiblePage'}));
  binding(next,'enabled',state('HasNextPage'));binding(previous,'enabled',state('HasPreviousPage'));
  binding(sortName,'text',{type:'binary',operation:'Concat',left:literal('String','Name · '),right:direction});
  const format=operand=>({type:'unary',operation:'FormatNumber',operand});
  const concat=(left,right)=>({type:'binary',operation:'Concat',left,right});
  binding(counter,'text',concat(concat(format(state('SelectedCount',{scope:'All'})),literal('String',' selected · ')),concat(format(state('FilteredCount')),literal('String',' records'))));
  binding(pageLabel,'text',concat(concat(format({type:'binary',operation:'Add',left:state('PageIndex'),right:literal('Number',1)}),literal('String',' / ')),format(state('PageCount'))));
  const chosen=randomUUID();
  op('create_variable',{variable:{id:chosen,name:'editedUser',type:'String',initialValue:{type:'String',string:''}}});
  const overlay=screen('editOverlay','Edit selected user',380,240);
  const overlayName=text(overlay,'Selected user','',340,40,{x:16,y:12,...titleProps});
  const overlayInput=node(overlay,'TextInput','Edit name',{x:16,y:68,width:340,height:38,placeholder:'Name'});
  const close=node(overlay,'Button','Close editor',{x:16,y:160,width:340,height:40,text:'Close'});
  binding(overlayName,'text',variable(chosen));
  scenario(grid,edit,[{type:'setVariable',variableId:chosen,expression:item('name')},{type:'openOverlay',screenId:overlay}]);
  scenario(overlay,close,[{type:'closeOverlay'}]);controls.overlay={name:overlayName,input:overlayInput,close};
  await flush();

  // 2. Catalog: one reusable card layout with record-relative data.
  const catalog=screen('catalog','Product Catalog');heading(catalog,'Product Catalog');
  const catalogData=dataset('Products',[
    {id:'p1',name:'Compact keyboard',price:'€49',category:'Hardware'},
    {id:'p2',name:'USB-C hub',price:'€35',category:'Hardware'},
    {id:'p3',name:'Notebook',price:'€12',category:'Office'}
  ]);
  const catalogOwner=collection('catalog',catalog,24,76,900,420,'Horizontal');
  const card=row('catalog',catalogOwner,280,210,{...panel,layout:'Vertical',paddingTop:14,paddingLeft:16,gap:12});
  const cardName=text(card,'Product name','Product',244,44,{fontSize:20,fontWeight:'Bold'});
  const cardCategory=text(card,'Category','Category',244),cardPrice=text(card,'Price','€0',244,40,{fontSize:22,fontWeight:'Bold'});
  const cardButton=node(card,'Button','Product details',{width:244,height:36,text:'Details'});
  repeater(catalogOwner,catalogData,card,empty(catalogOwner,280),[[cardName,'text','name'],[cardCategory,'text','category'],[cardPrice,'text','price']],
    {sort:[{binding:field('name')}],selection:'Single'});
  controls.catalog={cardName,cardButton};await flush();

  // 3. File Explorer: two levels of bounded nested collection, each branch expandable.
  const explorer=screen('explorer','File Explorer');heading(explorer,'File Explorer');
  const explorerData=dataset('Folders',[
    {id:'src',name:'src',files:[{id:'main',name:'Program.cs'},{id:'model',name:'Model.cs'}]},
    {id:'tests',name:'tests',files:[{id:'main',name:'Tests.cs'},{id:'fixture',name:'fixture.json'}]}
  ]);
  const tree=collection('explorer',explorer,24,76,900,520);
  const folder=row('explorer',tree,880,220,{...panel,layout:'Vertical',heightMode:'Content',gap:6,paddingTop:8,paddingLeft:12,paddingBottom:8});
  const toggle=node(folder,'Switch','Folder expanded',{width:820,height:36,text:'Folder',checked:true});
  const files=collection('files',folder,0,0,820,170,'Vertical',{heightMode:'Content',paddingLeft:24});
  const file=text(files,'File row','File',760,32);templates.files=file;
  repeater(files,explorerData,file,empty(files,760),[[file,'text','name']],null,true,'files');
  repeater(tree,explorerData,folder,empty(tree,880),[[toggle,'text','name']]);
  binding(files,'visible',control(toggle));controls.explorer={toggle,files,file};await flush();

  // 4. Kanban: lanes and cards share a nested template, not static copies.
  const kanban=screen('kanban','Kanban Board');heading(kanban,'Kanban Board');
  const kanbanData=dataset('Work lanes',[
    {id:'todo',title:'To do',cards:[{id:1,title:'Review requirements'},{id:2,title:'Prepare fixtures'}]},
    {id:'doing',title:'In progress',cards:[{id:1,title:'Collection runtime'}]},
    {id:'done',title:'Done',cards:[{id:1,title:'Template setup'}]}
  ]);
  const board=collection('kanban',kanban,24,76,912,520,'Horizontal');
  const lane=row('kanban',board,292,490,{...panel,layout:'Vertical',gap:10,paddingTop:12,paddingLeft:12});
  const laneTitle=text(lane,'Lane title','Lane',264,40,{fontSize:18,fontWeight:'Bold'});
  const cards=collection('cards',lane,0,0,264,430,'Vertical');
  const taskCard=frame(cards,'Task card',0,0,264,64,{backgroundColor:'#FFFFFF',borderColor:'#CBD5E1',borderWidth:1,cornerRadius:5});
  const task=text(taskCard,'Task title','Task',244,44,{x:10,y:10});templates.cards=taskCard;
  repeater(cards,kanbanData,taskCard,empty(cards,264),[[task,'text','title']],null,true,'cards');
  repeater(board,kanbanData,lane,empty(board,292),[[laneTitle,'text','title']]);
  controls.kanban={laneTitle,cards,task};await flush();

  // 5. Settings Accordion: disclosure is ordinary typed behavior on each record.
  const settings=screen('settings','Settings Accordion');heading(settings,'Settings Accordion');
  const settingsData=dataset('Setting sections',[
    {id:'account',name:'Account',detail:'Profile and account settings'},
    {id:'security',name:'Security',detail:'Authentication and access'},
    {id:'alerts',name:'Notifications',detail:'Email and activity notifications'}
  ]);
  const sections=collection('settings',settings,24,76,900,520);
  const section=row('settings',sections,900,110,{...panel,layout:'Vertical',heightMode:'Content',gap:6,paddingTop:8,paddingLeft:12,paddingBottom:8});
  const sectionToggle=node(section,'Switch','Section expanded',{width:860,height:34,text:'Section',checked:false});
  const sectionDetail=text(section,'Section content','Details',860,54);
  repeater(sections,settingsData,section,empty(sections,900),[[sectionToggle,'text','name'],[sectionDetail,'text','detail']]);
  binding(sectionDetail,'visible',control(sectionToggle));controls.settings={sectionToggle,sectionDetail};await flush();

  // 6. Advanced Form List: independent text, number, choice and protected fields per record.
  const forms=screen('forms','Advanced Form List');heading(forms,'Advanced Form List');
  const formsData=dataset('Form records',[{id:'a',name:'Alpha'},{id:'b',name:'Beta'},{id:'c',name:'Gamma'}]);
  const formOwner=collection('forms',forms,24,76,900,520);
  const form=row('forms',formOwner,900,124,{...panel,layout:'Vertical',gap:6,paddingTop:10,paddingLeft:12});
  const formTitle=text(form,'Record name','Record',860,28,{fontWeight:'Bold'});
  const formFields=frame(form,'Fields',0,0,860,58,{layout:'Horizontal',gap:8,crossAlignment:'Center'});
  const input=node(formFields,'TextInput','Record note',{width:250,height:38,placeholder:'Note'});
  const number=node(formFields,'NumericInput','Quantity',{width:140,height:38,minimum:0,maximum:10,value:1});
  const select=node(formFields,'Select','Status',{width:190,height:38,options:'draft=Draft\nready=Ready',value:'draft'});
  const password=node(formFields,'TextInput','Private demo',{width:210,height:38,inputType:'Password',placeholder:'Private'});
  repeater(formOwner,formsData,form,empty(formOwner,900),[[formTitle,'text','name']],{pageSize:2,selection:'Multiple'});
  controls.forms={formTitle,input,number,select,password};await flush();

  // 7. Scroll/Sticky Lab: one logical scroll container and a header pinned to the viewport.
  const lab=screen('scroll','Scroll & Sticky Lab');heading(lab,'Scroll & Sticky Lab');
  const labData=dataset('Scrolling records',Array.from({length:24},(_,i)=>({id:i+1,name:'Record '+(i+1)})));
  const scrollHost=frame(lab,'Scroll viewport',24,76,900,460,{...panel,layout:'Vertical',overflow:'ScrollVertical',gap:6});
  const sticky=frame(scrollHost,'Sticky header',0,0,890,42,{stickyVertical:'Top',backgroundColor:'#DCE7F5'});
  text(sticky,'Header title','Pinned header',870,32,{x:10,y:5,fontWeight:'Bold'});
  const scrollOwner=collection('scroll',scrollHost,0,0,890,100,'Vertical',{heightMode:'Content',gap:4});
  const scrollRow=text(scrollOwner,'Scrolling record','Record',890,38);templates.scroll=scrollRow;
  repeater(scrollOwner,labData,scrollRow,empty(scrollOwner,890),[[scrollRow,'text','name']]);
  controls.scroll={host:scrollHost,sticky,record:scrollRow};await flush();

  return {revision,pageId,screens,owners,templates,controls,variables:{chosen}};
}

export async function createCollectionsGallery(url,bearer){
  const documentId=randomUUID(),mcp=await connection(url,bearer,documentId);
  return {documentId,...await authorCollectionsGallery(mcp),mcp};
}
if(process.argv[1]&&import.meta.url===pathToFileURL(process.argv[1]).href){
  const [url,bearer]=process.argv.slice(2);
  if(!url||!bearer)throw Error('Usage: node create-collections-gallery.mjs <server-url> <bearer>');
  const {mcp,...gallery}=await createCollectionsGallery(url,bearer);
  console.log(JSON.stringify(gallery,null,2));
}
