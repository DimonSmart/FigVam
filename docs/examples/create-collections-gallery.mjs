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

export async function connection(url,bearer,documentId,name='Collection & Complex UI Gallery',create=true){
  const headers={Authorization:'Bearer '+bearer,'Content-Type':'application/json'};
  async function send(path,method,body){
    const res=await fetch(new URL(path,url),{method,headers,...(body===undefined?{}:{body:JSON.stringify(body)})});
    if(!res.ok)throw Error(method+' '+path+' '+res.status+': '+await res.text());
    return res.json();
  }
  if(create)await send('/api/v1/documents','POST',{documentId,name});
  const root='/api/v1/account/mcp-access';
  await send(root,'PUT',{enabled:true});
  await send(root+'/documents/'+documentId,'PUT',{enabled:true});
  const access=await send(root+'/tokens','POST',{name:'Collections gallery'});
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
  return {call:(name,args={})=>rpc('tools/call',{name,arguments:{...args,targetDocumentId:documentId}})};
}

// Every document mutation after the initial document/grant bootstrap uses MCP.
// One authored template per collection; the fixture is the only source of record multiplicity.
export async function authorCollectionsGallery(mcp,{editable=false}={}){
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
  function repeater(owner,datasetId,template,empty,bindings,view=null,useParentItem=false,array='rows',groupHeaderTemplateNodeId=null){
    op('set_repeater',{nodeId:owner,repeater:{datasetId,items:field(array,'Array'),templateNodeId:template,emptyViewNodeId:empty,
      itemKey:'id',bindings:bindings.map(([nodeId,property,name,expectedType])=>({nodeId,property,binding:field(name,expectedType)})),view,useParentItem,...(groupHeaderTemplateNodeId?{groupHeaderTemplateNodeId}:{})}});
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
  const all=node(header,'Checkbox','Select page',{width:36,height:32,text:'',allowIndeterminate:true});
  const sortName=node(header,'Button','Sort by name',{width:150,height:32,text:'Name'});
  for(const [name,w] of [['Email',220],['Role',108],['Active',88],['Action',100]])text(header,name,name,w,28,{fontWeight:'Bold'});
  const gridOwner=collection('grid',grid,24,158,900,340);
  const gridRow=row('grid',gridOwner,900,64,commonRow);
  const check=node(gridRow,'Checkbox','Select record',{width:36,height:32,text:''});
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
  const change=(name,expression)=>({path:(Array.isArray(name)?name:[name]).map(prop),expression});
  const update=(owner,...changes)=>collectionAction(owner,'UpdateItem',{target:'CurrentItem',changes});
  const insert=(owner,...changes)=>collectionAction(owner,'InsertItem',{changes});
  const button=(parent,name,x,y,w=100)=>node(parent,'Button',name,{...geom(x,y,w,34),text:name});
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
  binding(pageLabel,'text',{type:'if',condition:state('IsEmpty'),then:literal('String','0 / 0'),
    else:concat(concat(format({type:'binary',operation:'Add',left:state('PageIndex'),right:literal('Number',1)}),literal('String',' / ')),format(state('PageCount')))});
  const chosen=randomUUID();
  op('create_variable',{variable:{id:chosen,name:'editedUser',type:'String',initialValue:{type:'String',string:''}}});
  const overlay=screen('editOverlay','Edit selected user',380,240);
  const overlayName=text(overlay,'Selected user','',340,40,{x:16,y:12,...titleProps});
  const overlayInput=node(overlay,'TextInput','Edit name',{x:16,y:68,width:340,height:38,placeholder:'Name'});
  const close=node(overlay,'Button','Close editor',{x:16,y:160,width:340,height:40,text:'Close'});
  binding(overlayName,'text',variable(chosen));
  scenario(grid,edit,[{type:'setVariable',variableId:chosen,expression:item('name')},{type:'openOverlay',screenId:overlay}]);
  scenario(overlay,close,[{type:'closeOverlay'}]);controls.overlay={name:overlayName,input:overlayInput,close};
  if(editable){
    // The overlay binding initializes a fresh local draft from the captured record.
    binding(overlayInput,'value',item('name'));
    const save=button(overlay,'Save',16,112,160);
    scenario(overlay,save,[collectionAction(gridOwner,'UpdateItem',{target:'CapturedItem',changes:[change('name',control(overlayInput))]}),{type:'closeOverlay'}]);
    const add=button(grid,'Add user',24,610,140),remove=button(grid,'Remove selected',180,610,180),reset=button(grid,'Reset data',380,610,130);
    scenario(grid,add,[insert(gridOwner,change('name',literal('String','New user')),change('email',literal('String','new@example.test')),change('role',literal('String','Viewer')),change('active',literal('Boolean',true)))]);
    scenario(grid,remove,[collectionAction(gridOwner,'RemoveItem',{target:'SelectedItems'})]);
    scenario(grid,reset,[collectionAction(gridOwner,'ResetDataset')]);
    scenario(grid,active,[update(gridOwner,change('active',eventValue))],'Change');
    Object.assign(controls.grid,{add,remove,reset});controls.overlay.save=save;
  }
  await flush();

  // 2. Catalog: one reusable card layout with record-relative data.
  const products=[
    {id:'p1',name:'Compact keyboard',price:'€49',category:'Hardware',color:'#2457A6'},
    {id:'p2',name:'USB-C hub',price:'€35',category:'Hardware',color:'#D15B26'},
    {id:'p3',name:'Notebook',price:'€12',category:'Office',color:'#197A57'},
    {id:'p4',name:'Desk lamp',price:'€29',category:'Office',color:'#9248B0'},
    {id:'p5',name:'Headphones',price:'€69',category:'Hardware',color:'#B84658'},
    {id:'p6',name:'Mouse pad',price:'€15',category:'Office',color:'#266F83'},
    {id:'p7',name:'Portable charger',price:'€39',category:'Hardware',color:'#B38C27'},
    {id:'p8',name:'Travel mouse',price:'€24',category:'Hardware',color:'#4B586F'}
  ];
  // Local document assets, not remote resources. Each image has a distinct fill.
  for(const product of products){
    const uploaded=(await mcp.call('upload_asset',{svg:'<svg xmlns="http://www.w3.org/2000/svg" width="244" height="78"><rect width="244" height="78" fill="'+product.color+'"/><circle cx="210" cy="39" r="20" fill="#FFFFFF"/></svg>'})).structuredContent;
    if(!uploaded?.assetId||uploaded.revision!==revision+1)throw Error('Unexpected image upload result');
    product.image={assetId:uploaded.assetId};revision=uploaded.revision;
  }
  const catalog=screen('catalog','Product Catalog');heading(catalog,'Product Catalog');
  const catalogData=dataset('Products',products);
  const catalogSearch=node(catalog,'TextInput','Search products',{...geom(24,62,360,38),placeholder:'Search products'});
  const catalogSort=node(catalog,'Button','Sort products',{...geom(400,62,150,38),text:'Sort name'});
  const catalogNext=node(catalog,'Button','Next products',{...geom(720,550,180,38),text:'Next'});
  const catalogPrev=node(catalog,'Button','Previous products',{...geom(520,550,180,38),text:'Previous'});
  const catalogOwner=collection('catalog',catalog,24,118,900,420,'Horizontal');
  const card=row('catalog',catalogOwner,280,370,{...panel,layout:'Vertical',paddingTop:14,paddingLeft:16,gap:12});
  const cardImage=node(card,'Image','Product image',{width:244,height:78,asset:products[0].image,fit:'Contain'});
  const cardName=text(card,'Product name','Product',244,44,{fontSize:20,fontWeight:'Bold'});
  const cardCategory=text(card,'Category','Category',244),cardPrice=text(card,'Price','€0',244,40,{fontSize:22,fontWeight:'Bold'});
  const cardButton=node(card,'Button','Product details',{width:244,height:36,text:'Details'});
  const favorite=node(card,'Checkbox','Favorite',{width:244,height:34,text:'Favorite'});
  repeater(catalogOwner,catalogData,card,empty(catalogOwner,280),[[cardImage,'asset','image','Object'],[cardName,'text','name'],[cardCategory,'text','category'],[cardPrice,'text','price']],
    {sort:[{binding:field('name')}],searchFields:[field('name'),field('category')],pageSize:2,selection:'Multiple'});
  binding(favorite,'checked',collectionState(catalogOwner,'IsItemSelected'));
  scenario(catalog,favorite,[collectionAction(catalogOwner,'ToggleItem')],'Change');
  scenario(catalog,catalogSearch,[collectionAction(catalogOwner,'SetSearch',{expression:eventValue})],'Change');
  scenario(catalog,catalogSort,[collectionAction(catalogOwner,'SetSort',{sort:[{binding:field('name'),descending:true}]})]);
  scenario(catalog,catalogNext,[collectionAction(catalogOwner,'NextPage')]);
  scenario(catalog,catalogPrev,[collectionAction(catalogOwner,'PreviousPage')]);
  binding(catalogNext,'enabled',collectionState(catalogOwner,'HasNextPage'));binding(catalogPrev,'enabled',collectionState(catalogOwner,'HasPreviousPage'));
  const chosenProduct=randomUUID();
  op('create_variable',{variable:{id:chosenProduct,name:'chosenProduct',type:'String',initialValue:{type:'String',string:''}}});
  const productOverlay=screen('productOverlay','Product details',380,180);
  const productTitle=text(productOverlay,'Selected product','',340,40,{x:16,y:12,...titleProps});
  const productClose=node(productOverlay,'Button','Close details',{x:16,y:104,width:340,height:40,text:'Close'});
  binding(productTitle,'text',variable(chosenProduct));
  scenario(catalog,cardButton,[{type:'setVariable',variableId:chosenProduct,expression:item('name')},{type:'openOverlay',screenId:productOverlay}]);
  scenario(productOverlay,productClose,[{type:'closeOverlay'}]);
  controls.catalog={cardName,cardImage,cardButton,favorite,search:catalogSearch,sort:catalogSort,next:catalogNext,previous:catalogPrev,chosenProduct,
    assets:Object.fromEntries(products.map(p=>[p.id,p.image.assetId])),colors:Object.fromEntries(products.map(p=>[p.id,p.color]))};
  if(editable){
    const repr=button(catalog,'Price sort',24,550,140),mutate=button(catalog,'Update product',180,550,160);
    scenario(catalog,repr,[collectionAction(catalogOwner,'SetSort',{sort:[{binding:field('price')} ]})]);
    scenario(catalog,mutate,[collectionAction(catalogOwner,'UpdateItem',{target:'ExplicitKey',expression:literal('String','s:p1'),changes:[change('price',literal('String','€01')),change('category',literal('String','Office')),change(['image','assetId'],literal('String',products[1].image.assetId))]})]);
    Object.assign(controls.catalog,{repr,mutate});
  }await flush();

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
  const fileRoot=editable?frame(files,'Editable file row',0,0,760,40,{layout:'Horizontal',gap:8}):null;
  const file=text(fileRoot??files,'File row','File',editable?400:760,32);templates.files=fileRoot??file;
  let fileRename;
  if(editable)fileRename=node(fileRoot,'TextInput','Rename file',{width:300,height:32,placeholder:'Rename'});
  repeater(files,explorerData,fileRoot??file,empty(files,760),[[file,'text','name']],null,true,'files');
  repeater(tree,explorerData,folder,empty(tree,880),[[toggle,'text','name']]);
  binding(files,'visible',control(toggle));controls.explorer={toggle,files,file};
  if(editable){
    const addFile=button(folder,'Add file',0,0,120),removeFolder=button(folder,'Delete folder',0,0,120);
    binding(fileRename,'value',item('name'));
    scenario(explorer,fileRename,[update(files,change('name',eventValue))],'Submit');
    scenario(explorer,addFile,[insert(files,change('name',literal('String','New.cs')))]);
    scenario(explorer,removeFolder,[collectionAction(tree,'RemoveItem',{target:'CurrentItem'})]);
    Object.assign(controls.explorer,{fileRename,addFile,removeFolder});
  }await flush();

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
  controls.kanban={laneTitle,cards,task};
  if(editable){
    const move=button(taskCard,'Move to doing',10,40,150),addCard=button(lane,'Add task',0,0,130);
    scenario(kanban,move,[collectionAction(cards,'MoveItem',{target:'CurrentItem',destinationRepeaterId:cards,destinationParentKey:literal('String','s:doing')})]);
    scenario(kanban,addCard,[insert(cards,change('title',literal('String','New task')))]);
    Object.assign(controls.kanban,{move,addCard});
  }await flush();

  // 5. Settings Accordion: disclosure is ordinary typed behavior on each record.
  const settings=screen('settings','Settings Accordion');heading(settings,'Settings Accordion');
  const settingsData=dataset('Setting sections',[
    {id:'account',name:'Account',detail:'Profile and account settings',extra:true},
    {id:'security',name:'Security',detail:'Authentication and access',extra:false},
    {id:'alerts',name:'Notifications',detail:'Email and activity notifications',extra:true}
  ]);
  const sections=collection('settings',settings,24,76,900,520);
  const section=row('settings',sections,900,110,{...panel,layout:'Vertical',heightMode:'Content',gap:6,paddingTop:8,paddingLeft:12,paddingBottom:8});
  const sectionToggle=node(section,'Switch','Section expanded',{width:860,height:34,text:'Section',checked:false});
  const sectionDetail=text(section,'Section content','Details',860,54);
  const sectionExtra=text(section,'Optional section note','Additional settings',860,24);
  const sectionInput=node(section,'TextInput','Section draft',{width:860,height:38,placeholder:'Section draft'});
  repeater(sections,settingsData,section,empty(sections,900),[[sectionToggle,'text','name'],[sectionDetail,'text','detail'],[sectionExtra,'visible','extra','Boolean']]);
  binding(sectionDetail,'visible',control(sectionToggle));
  binding(sectionInput,'visible',control(sectionToggle));
  controls.settings={sectionToggle,sectionDetail,sectionExtra,sectionInput};await flush();

  // 6. Advanced Form List: independent text, number, choice and protected fields per record.
  const forms=screen('forms','Advanced Form List');heading(forms,'Advanced Form List');
  const formsData=dataset('Form records',[{id:'a',name:'Alpha'},{id:'b',name:'Beta'},{id:'c',name:'Gamma'}].map(record=>editable?{...record,quantity:1,status:'draft'}:record));
  const formOwner=collection('forms',forms,24,76,900,520);
  const form=row('forms',formOwner,900,124,{...panel,layout:'Vertical',gap:6,paddingTop:10,paddingLeft:12});
  const formTitle=text(form,'Record name','Record',860,28,{fontWeight:'Bold'});
  const formFields=frame(form,'Fields',0,0,860,58,{layout:'Horizontal',gap:8,crossAlignment:'Center'});
  const input=node(formFields,'TextInput','Record note',{width:250,height:38,placeholder:'Note'});
  const number=node(formFields,'NumericInput','Quantity',{width:140,height:38,minimum:0,maximum:10,value:1});
  const select=node(formFields,'Select','Status',{width:190,height:38,options:'draft=Draft\nready=Ready',value:'draft'});
  const password=node(formFields,'TextInput','Private demo',{width:210,height:38,inputType:'Password',placeholder:'Private'});
  repeater(formOwner,formsData,form,empty(formOwner,900),[[formTitle,'text','name']],{pageSize:2,selection:'Multiple'});
  controls.forms={formTitle,input,number,select,password};
  if(editable){
    binding(input,'value',item('name'));binding(number,'value',item('quantity','Number'));binding(select,'value',item('status'));
    scenario(forms,input,[update(formOwner,change('name',eventValue))],'Submit');
    scenario(forms,number,[update(formOwner,change('quantity',eventValue))],'Change');
    scenario(forms,select,[update(formOwner,change('status',eventValue))],'Change');
  }await flush();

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


  // 8. Group headers are authored nodes and participate in the ordinary layout and event pipeline.
  const groupState=field=>({type:'groupState',field});
  const binary=(operation,left,right)=>({type:'binary',operation,left,right});
  function groupedCollection(key,parent,screenId,data,x,y,w,h,useParent=false,array='rows',pageSize=3){
    const owner=collection(key,parent,x,y,w,h,'Vertical',{heightMode:useParent?'Content':'Fixed'});
    const header=frame(owner,key+' group template',0,0,w,44,{...commonRow,backgroundColor:'#DCE7F5'});
    const expand=node(header,'Button','Toggle group',{width:100,height:32,text:'Collapse'});
    const all=node(header,'Checkbox','Select group',{width:36,height:32,text:'',allowIndeterminate:true});
    const label=text(header,'Group label','',Math.max(100,w-350),32,{fontWeight:'Bold'});
    const count=text(header,'Group count','',160,32);
    const record=row(key,owner,w,50,commonRow);
    const check=node(record,'Checkbox','Select issue',{width:36,height:32,text:''});
    const title=text(record,'Issue title','Issue',Math.max(100,w-300),32);
    const note=node(record,'TextInput','Issue note',{width:180,height:32,placeholder:'Note'});
    repeater(owner,data,record,empty(owner,w),[[title,'text','title']],{groupBy:field('status'),searchFields:[field('title')],pageSize,selection:'Multiple'},useParent,array,header);
    binding(label,'text',groupState('GroupLabel'));
    binding(count,'text',concat(format(groupState('GroupSelectedCount')),concat(literal('String',' / '),format(groupState('GroupItemCount')))));
    const full=binary('Equal',groupState('GroupSelectedCount'),groupState('GroupItemCount'));
    binding(all,'checked',full);
    binding(all,'indeterminate',binary('And',binary('GreaterThan',groupState('GroupSelectedCount'),literal('Number',0)),binary('LessThan',groupState('GroupSelectedCount'),groupState('GroupItemCount'))));
    scenario(screenId,all,[{type:'if',condition:full,thenActions:[collectionAction(owner,'ClearGroupSelection')],elseActions:[collectionAction(owner,'SelectGroup')]}],'Change');
    scenario(screenId,expand,[collectionAction(owner,'ToggleGroup')]);
    binding(expand,'text',{type:'if',condition:groupState('IsExpanded'),then:literal('String','Collapse'),else:literal('String','Expand')});
    binding(check,'checked',collectionState(owner,'IsItemSelected'));
    scenario(screenId,check,[collectionAction(owner,'ToggleItem')],'Change');
    return {owner,header,expand,all,label,count,title,note,check};
  }
  const groupedScreen=screen('grouped','Grouped Issue List');heading(groupedScreen,'Grouped Issue List');
  const issues=dataset('Issues',[
    {id:'a',title:'Review requirements',status:'Open'},{id:'b',title:'Fix sorting',status:'Open'},
    {id:'c',title:'Add tests',status:'Open'},{id:'d',title:'Review docs',status:'Open'},
    {id:'e',title:'Publish release',status:'Closed'},{id:'f',title:'Archive build',status:'Closed'}]);
  const grouped=groupedCollection('grouped',groupedScreen,groupedScreen,issues,24,118,900,400);
  const groupSearch=node(groupedScreen,'TextInput','Search issues',{...geom(24,62,320,38),placeholder:'Search issues'});
  const expandAll=node(groupedScreen,'Button','Expand all',{...geom(360,62,150,38),text:'Expand all'});
  const collapseAll=node(groupedScreen,'Button','Collapse all',{...geom(530,62,150,38),text:'Collapse all'});
  const nextGroup=node(groupedScreen,'Button','Next page',{...geom(750,550,150,38),text:'Next'});
  const previousGroup=node(groupedScreen,'Button','Previous page',{...geom(580,550,150,38),text:'Previous'});
  scenario(groupedScreen,groupSearch,[collectionAction(grouped.owner,'SetSearch',{expression:eventValue})],'Change');
  for(const [id,operation] of [[expandAll,'ExpandAllGroups'],[collapseAll,'CollapseAllGroups'],[nextGroup,'NextPage'],[previousGroup,'PreviousPage']])
    scenario(groupedScreen,id,[collectionAction(grouped.owner,operation)]);
  binding(nextGroup,'enabled',collectionState(grouped.owner,'HasNextPage'));
  binding(previousGroup,'enabled',collectionState(grouped.owner,'HasPreviousPage'));
  controls.grouped={...grouped,search:groupSearch,expandAll,collapseAll,next:nextGroup,previous:previousGroup};
  if(editable){
    const changeStatus=button(groupedScreen,'Close issue A',24,550,160);
    scenario(groupedScreen,changeStatus,[collectionAction(grouped.owner,'UpdateItem',{target:'ExplicitKey',expression:literal('String','s:a'),changes:[change('status',literal('String','Closed'))]})]);
    controls.grouped.changeStatus=changeStatus;
  }await flush();

  // 9. Two parent occurrences reuse the same child collection and typed group keys.
  const nestedScreen=screen('nested','Nested Collection Lab');heading(nestedScreen,'Nested Collection Lab');
  const nestedData=dataset('Teams',[
    {id:'alpha',name:'Alpha',issues:[{id:'one',title:'Alpha issue',status:'Open'}]},
    {id:'beta',name:'Beta',issues:[{id:'one',title:'Beta issue',status:'Open'}]}]);
  const teams=collection('nested',nestedScreen,24,76,900,520);
  const team=row('nested',teams,900,200,{...panel,layout:'Vertical',heightMode:'Content',gap:6});
  const teamTitle=text(team,'Team name','Team',860,36,{fontWeight:'Bold'});
  const child=groupedCollection('nestedChild',team,nestedScreen,nestedData,0,0,880,150,true,'issues',3);
  repeater(teams,nestedData,team,empty(teams,900),[[teamTitle,'text','name']]);
  controls.nested={teams,teamTitle,child};await flush();

  return {revision,pageId,screens,owners,templates,controls,variables:{chosen}};
}

export async function createCollectionsGallery(url,bearer,options){
  const documentId=randomUUID(),mcp=await connection(url,bearer,documentId);
  return {documentId,...await authorCollectionsGallery(mcp,options),mcp};
}
if(process.argv[1]&&import.meta.url===pathToFileURL(process.argv[1]).href){
  const [url,bearer]=process.argv.slice(2);
  if(!url||!bearer)throw Error('Usage: node create-collections-gallery.mjs <server-url> <bearer>');
  const {mcp,...gallery}=await createCollectionsGallery(url,bearer);
  console.log(JSON.stringify(gallery,null,2));
}
