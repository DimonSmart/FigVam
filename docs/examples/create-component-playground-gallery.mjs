import { randomUUID as id } from 'node:crypto';
import { pathToFileURL } from 'node:url';
import { connection } from './create-collections-gallery.mjs';

export async function createComponentPlaygroundGallery(url,bearer) {
  const documentId=id(), mcp=await connection(url,bearer,documentId,'Component Playground Gallery');
  let revision=(await mcp.call('get_document')).structuredContent.revision;
  const base='/api/v1/documents/'+documentId,headers={Authorization:'Bearer '+bearer};
  async function send(path,method,body,contentType='application/json'){
    const response=await fetch(new URL(base+path,url),{method,headers:{...headers,'Content-Type':contentType},body:contentType==='application/json'?JSON.stringify(body):body});
    if(!response.ok)throw Error(method+' '+path+' '+response.status+': '+await response.text());
    return response.json();
  }
  async function command(name,args){
    const result=await send('/commands/'+name,'POST',{commandId:id(),...args});
    revision=result.revision;return result;
  }
  const assetId=id(),alternateAssetId=id(),tokenId=id(),alternateTokenId=id(),styleId=id(),alternateStyleId=id();
  const imageMarkup=(background,foreground)=>'<svg xmlns="http://www.w3.org/2000/svg" width="160" height="90" viewBox="0 0 160 90"><rect width="160" height="90" fill="'+background+'"/><circle cx="80" cy="45" r="28" fill="'+foreground+'"/></svg>';
  await send('/assets/'+assetId+'?commandId='+id(),'PUT',imageMarkup('#E0E7FF','#765443'),'image/svg+xml');
  await send('/assets/'+alternateAssetId+'?commandId='+id(),'PUT',imageMarkup('#FEF3C7','#9A3412'),'image/svg+xml');
  revision=(await mcp.call('get_document')).structuredContent.revision;
  const color=(red,green,blue)=>({type:'color',red,green,blue,alpha:255});
  await command('add-token',{tokenId,name:'Gallery / Surface',type:0,values:{Light:{expression:'literal',value:color(224,231,255)},Dark:{expression:'literal',value:color(35,47,63)}}});
  await command('add-token',{tokenId:alternateTokenId,name:'Gallery / Surface Alt',type:0,values:{Light:{expression:'literal',value:color(254,243,199)},Dark:{expression:'literal',value:color(120,53,15)}}});
  await command('upsert-style',{expectedRevision:revision,style:{id:styleId,name:'Gallery / Title',type:0,fields:{textColor:color(23,34,52)}}});
  await command('upsert-style',{expectedRevision:revision,style:{id:alternateStyleId,name:'Gallery / Secondary Title',type:0,fields:{textColor:color(154,52,18)}}});
  let operations=[];
  function op(command,args){operations.push({id:'step'+operations.length,command,arguments:args});}
  async function flush(){
    if(!operations.length)return;
    const result=(await mcp.call('execute_batch',{expectedRevision:revision,operations})).structuredContent;
    if(result?.revision!==revision+1)throw Error('Batch rejected: '+JSON.stringify(result));
    revision=result.revision;operations=[];
  }
  const pageId=id();op('create_page',{pageId,name:'Component Playground Gallery'});
  function screen(name){const screenId=id();op('create_screen',{pageId,screenId,name,width:900,height:620});return screenId;}
  function node(parentId,kind,name,properties={}){const nodeId=id();op('create_node',{parentId,nodeId,kind,name,properties});return nodeId;}
  const geometry=(x,y,width,height)=>({x,y,width,height,widthMode:'Fixed',heightMode:'Fixed'});
  function label(parent,name,value,x,y,width=850){return node(parent,'Text',name,{...geometry(x,y,width,42),text:value,fontSize:15,textColor:'#263449'});}
  function instance(parentId,componentId,position,name){const nodeId=id();op('create_component_instance',{componentId,parentId,position,nodeId});if(name)op('rename_node',{nodeId,name});return nodeId;}
  function definition(rootNodeId,name){const componentId=id();op('create_component',{componentId,rootNodeId,name,description:'Playground demonstration'});return componentId;}
  function card(parent,name,x,y,color){
    const root=node(parent,'Frame',name,{...geometry(x,y,300,200),layout:'Vertical',gap:6,paddingTop:10,paddingLeft:12,backgroundColor:color,cornerRadius:8});
    const title=label(root,'Title','Product card',0,0,260);
    const slot=node(root,'Frame','Content',{width:260,height:40,layout:'Horizontal'});
    const componentId=definition(root,name),parameterId=id(),slotId=id(),variantId=id();
    op('add_component_parameter',{definitionId:componentId,parameterId,name:'Title',type:'Text',defaultValue:{valueType:'text',value:'Product card'},nodeId:title,property:'text'});
    op('add_component_slot',{definitionId:componentId,slotId,name:'Content',containerNodeId:slot});
    op('add_component_variant',{definitionId:componentId,variantId,name:'Featured',kind:'Selected',baseVariantId:null,parameterChanges:{[parameterId]:{valueType:'text',value:'Featured product'}}});
    return {componentId,rootNodeId:root,titleNodeId:title,slotNodeId:slot,parameterId,slotId,variantId};
  }
  const library=screen('01 — Parameters & Variants');
  label(library,'Instructions','Open Gallery / Card in Playground. Change the seven typed parameters, select Featured / Sale, and reset to Base.',20,10);
  const a=card(library,'Gallery / Card',20,90,'#E0E7FF');
  const price=label(a.rootNodeId,'Price','€249',0,0,240);
  const image=node(a.rootNodeId,'Image','Product image',{...geometry(0,0,90,50),asset:{assetId}});
  const parameterIds={Title:a.parameterId};
  function parameter(name,type,defaultValue,nodeId,property,extra={}){
    const parameterId=id();parameterIds[name]=parameterId;
    op('add_component_parameter',{definitionId:a.componentId,parameterId,name,type,defaultValue,nodeId,property,...extra});
  }
  parameter('Price size','Number',{valueType:'number',value:15},price,'fontSize');
  parameter('Show image','Bool',{valueType:'bool',value:true},image,'visible');
  parameter('Image','Asset',{valueType:'asset',assetId},image,'asset');
  parameter('Image fit','Enum',{valueType:'enum',value:'Contain'},image,'fit',{enumValues:['Contain','Cover','Stretch']});
  parameter('Surface','TokenReference',{valueType:'token',tokenId},a.rootNodeId,'backgroundColor',{tokenType:'Color'});
  parameter('Price style','StyleReference',{valueType:'style',styleId},price,'textStyle',{styleType:'TextStyle'});
  const saleId=id();
  op('add_component_variant',{definitionId:a.componentId,variantId:saleId,name:'Sale',kind:'Custom',baseVariantId:a.variantId,parameterChanges:{[a.parameterId]:{valueType:'text',value:'Long product title — Espresso Pro special edition'}}});
  const b=card(library,'Gallery / Card v2',350,90,'#D1FAE5');
  const outer=node(library,'Frame','Nested card',{...geometry(20,250,350,180),layout:'Vertical'});
  const nested=instance(outer,a.componentId,0,'Nested card item'),container=definition(outer,'Gallery / Nested card');
  await flush();

  const ordinary=screen('03 — Slots & Nested Components');
  label(ordinary,'Instructions','Open the first instance in Playground: inspect its Content slot, remove or add text and nested components, then restore.',20,10);
  const row=node(ordinary,'Frame','Cards',{...geometry(20,80,850,440),layout:'Horizontal',gap:20});
  const first=instance(row,a.componentId,0,'Espresso Pro instance'),inherited=instance(row,a.componentId,1,'Inherited card');
  op('set_instance_variant',{nodeId:first,variantId:a.variantId});
  op('set_instance_parameter',{nodeId:first,parameterId:a.parameterId,value:{valueType:'text',value:'Espresso Pro'}});
  const child=label(first,'Supplied content','In stock',0,0,200);
  op('set_component_slot_content',{nodeId:first,slotId:a.slotId,contentNodeIds:[child]});
  const nestedScreen=screen('02 — Responsive Layout & Themes');
  label(nestedScreen,'Instructions','Open Gallery / Responsive card; change viewport, Light/Dark, and zoom. Compare Fixed, Fill and Content.',20,10);
  instance(ordinary,container,2,'Nested card');
  const responsiveRoot=node(nestedScreen,'Frame','Responsive card',{...geometry(20,80,480,250),widthMode:'Fill',heightMode:'Content',layout:'Vertical',gap:12,backgroundColor:{tokenId}});
  const responsiveRow=node(responsiveRoot,'Frame','Wrap row',{widthMode:'Fill',heightMode:'Content',layout:'Horizontal',layoutWrap:true,gap:8});
  for(const name of ['Fixed','Content','Fill'])node(responsiveRow,'Text',name,{width:120,height:40,widthMode:name,heightMode:'Fixed',text:name});
  const grid=node(responsiveRoot,'Frame','Grid',{widthMode:'Fill',heightMode:'Content',layout:'Grid',gridColumns:'Fill:1, Fill:1',gridRows:'Content',gap:8});
  label(grid,'Column A','Grid A',0,0,100);label(grid,'Column B','Grid B',0,0,100);
  const responsiveComponent=definition(responsiveRoot,'Gallery / Responsive card');
  await flush();

  const collection=screen('07 — Collections & Behavior');
  label(collection,'Instructions','Open Gallery / Products. Inspect row occurrences, groups and the empty view; local behavior is on screen 08.',20,10);
  const owner=node(collection,'Frame','Products',{...geometry(20,80,850,450),layout:'Vertical',gap:10});
  const template=instance(owner,a.componentId,0,'Item template');
  const boundChild=label(template,'Bound product name','Product',0,0,230);
  op('set_component_slot_content',{nodeId:template,slotId:a.slotId,contentNodeIds:[boundChild]});
  const empty=instance(owner,a.componentId,1,'Empty view');
  const header=instance(owner,a.componentId,2,'Group header');
  op('set_instance_parameter',{nodeId:empty,parameterId:a.parameterId,value:{valueType:'text',value:'No products'}});
  op('set_instance_parameter',{nodeId:header,parameterId:a.parameterId,value:{valueType:'text',value:'Product group'}});
  const field=(name,expectedType='String')=>({path:[{type:'property',name}],operation:'Value',expectedType});
  const datasetId=id();op('create_dataset',{datasetId,name:'Products',fixtureJson:JSON.stringify({rows:[{id:1,name:'Espresso',group:'Coffee'},{id:2,name:'Latte',group:'Coffee'},{id:3,name:'Matcha',group:'Tea'}]})});
  op('set_repeater',{nodeId:owner,repeater:{datasetId,items:field('rows','Array'),templateNodeId:template,emptyViewNodeId:empty,groupHeaderTemplateNodeId:header,itemKey:'id',bindings:[{nodeId:boundChild,property:'text',binding:field('name')}],view:{groupBy:field('group'),pageSize:10}}});
  const collectionComponent=definition(owner,'Gallery / Products');
  const controls=screen('06 — Tabs & Disclosure Controls');
  label(controls,'Instructions','Open each actual control or template in Playground. Use Interactive and Inspect State and compare the selected values.',20,10);
  const basic=screen('04 — Basic Control Templates');
  label(basic,'Instructions','Open each full template from its inspector. Interact and inspect states; verify values are temporary.',20,10);
  const basicIds={};
  for(const [index,kind] of ['Checkbox','RadioButton','Switch','TextInput','Slider','ProgressBar'].entries()){
    const nodeId=node(basic,kind,kind,{...geometry(30+(index%2)*360,160+Math.floor(index/2)*85,300,42)});
    const componentId=id();op('create_default_control_template',{nodeId,componentId});basicIds[kind]={nodeId,componentId};
  }
  const button=node(basic,'Button','Custom button',{...geometry(20,80,200,45),text:'Buy now'});
  const buttonComponent=id();op('create_default_control_template',{nodeId:button,componentId:buttonComponent});
  const disclosureId=node(controls,'Select','Disclosure selector',{...geometry(20,70,260,45),value:'coffee',options:'coffee=Coffee\ntea=Tea',placeholder:'Choose a drink'});
  const disclosureComponent=id();op('create_default_control_template',{nodeId:disclosureId,componentId:disclosureComponent});
  const disclosureIds={Select:{nodeId:disclosureId,componentId:disclosureComponent}};
  for(const [index,[kind,properties]] of Object.entries({ComboBox:{options:'coffee=Coffee\ntea=Tea',value:'coffee'},DatePicker:{value:'2026-12-10'},TimePicker:{value:'12:00'},ColorPicker:{value:'#765443FF'}}).entries()){
    const nodeId=node(controls,kind,kind,{...geometry(310+(index%2)*280,70+Math.floor(index/2)*65,250,42),...properties});
    const componentId=id();op('create_default_control_template',{nodeId,componentId});disclosureIds[kind]={nodeId,componentId};
  }
  const tabsId=node(controls,'TabControl','Product tabs',{...geometry(20,210,800,370)});
  const numericScreen=screen('05 — NumericInput & Parts');
  label(numericScreen,'Instructions','Open the full NumericInput or its Increment/Decrement role. Change value, range and step.',20,10);
  const numericId=node(numericScreen,'NumericInput','Custom quantity',{...geometry(30,90,240,45),minimum:0,maximum:20,step:2,value:4});
  const numericComponent=id();op('create_default_control_template',{nodeId:numericId,componentId:numericComponent});
  const partRoot=node(numericScreen,'Frame','Increment part',{...geometry(320,90,42,42),backgroundColor:'#D1FAE5',cornerRadius:8});
  label(partRoot,'Increment symbol','+',4,0,34);
  const partComponent=definition(partRoot,'Gallery / Increment part');
  op('set_control_template_roles',{componentId:partComponent,controlTemplateRoles:{controlKind:'NumericInput',roles:{[partRoot]:'Increment'}}});
  const decrementRoot=node(numericScreen,'Frame','Decrement part',{...geometry(380,90,42,42),backgroundColor:'#FDE68A',cornerRadius:8});
  label(decrementRoot,'Decrement symbol','−',4,0,34);
  const decrementComponent=definition(decrementRoot,'Gallery / Decrement part');
  op('set_control_template_roles',{componentId:decrementComponent,controlTemplateRoles:{controlKind:'NumericInput',roles:{[decrementRoot]:'Decrement'}}});
  await flush();
  async function readNode(nodeId,fields){
    const res=await fetch(new URL('/api/v1/documents/'+documentId+'/nodes/'+nodeId+'?fields='+fields+'&revision='+revision,url),{headers:{Authorization:'Bearer '+bearer}});
    if(!res.ok)throw Error('Read node failed: '+await res.text());
    return (await res.json()).items[0];
  }
  const tabs=(await readNode(tabsId,'tabControl')).tabControl;
  const numeric=(await readNode(numericId,'controlTemplate')).controlTemplate;
  // REST exposes numeric enums; the MCP batch accepts string enum values except flags.
  const placement=typeof tabs.placement==='number'?['Top','Bottom','Left','Right'][tabs.placement]:tabs.placement;
  op('set_tab_control',{nodeId:tabsId,tabControl:{...tabs,placement,tabs:tabs.tabs.map((tab,i)=>i===0?{...tab,headerTemplate:tabs.headerTemplate}:tab)}});
  op('set_control_template',{nodeId:numericId,controlTemplate:{...numeric,partTemplates:{...numeric.partTemplates,Increment:{assignment:{definitionId:partComponent,contextBindings:{},stateVariants:[]},parameterOverrides:{}},Decrement:{assignment:{definitionId:decrementComponent,contextBindings:{},stateVariants:[]},parameterOverrides:{}}}}});
  await flush();

  const diagnostic=screen('08 — Diagnostics & Comparison');
  label(diagnostic,'Instructions','Open Gallery / Card. Duplicate A to B, vary theme and parameters, inspect both, and restore A.',20,10);
  instance(diagnostic,a.componentId,1,'Comparison source');
  const incompleteRoot=node(diagnostic,'Frame','Incomplete button',{...geometry(350,100,180,60),backgroundColor:'#FDE68A'});
  const incomplete=definition(incompleteRoot,'Gallery / Incomplete button');
  op('set_control_template_roles',{componentId:incomplete,controlTemplateRoles:{controlKind:'Button',roles:{}}});
  const behaviorRoot=node(diagnostic,'Frame','Local behavior',{...geometry(20,300,420,150),layout:'Horizontal',gap:8});
  const action=node(behaviorRoot,'Button','Local action',{text:'Set value'});
  const external=node(behaviorRoot,'Button','External navigation',{text:'Navigate away'});
  const behaviorComponent=definition(behaviorRoot,'Gallery / Local behavior');
  await flush();
  // Author scenarios through the same HTTP command endpoints as the behavior gallery.
  const variableId=id(),scalar={type:2,number:0};
  await command('create-variable',{expectedRevision:revision,variable:{id:variableId,name:'Playground counter',type:2,initialValue:scalar,allowNull:false}});
  await command('create-scenario',{expectedRevision:revision,scenario:{id:id(),screenId:diagnostic,nodeId:action,event:0,actions:[{type:'setVariable',variableId,expression:{type:'literal',value:{type:2,number:1}}}]}});
  await command('create-scenario',{expectedRevision:revision,scenario:{id:id(),screenId:diagnostic,nodeId:external,event:0,actions:[{type:'navigate',screenId:library}]}});

  return {documentId,pageId,revision,screens:{library,responsive:nestedScreen,ordinary,basic,numeric:numericScreen,controls,collection,diagnostic},parameterIds,saleId,assetId,alternateAssetId,tokenId,alternateTokenId,styleId,alternateStyleId,responsiveComponent,collectionComponent,behaviorComponent,incomplete,variableId,basicIds,disclosureIds,decrementComponent,source:a.componentId,rootNodeId:a.rootNodeId,titleNodeId:a.titleNodeId,priceNodeId:price,imageNodeId:image,replacement:b.componentId,parameterId:a.parameterId,variantId:a.variantId,slotId:a.slotId,first,inherited,child,collection:{owner,template,empty,header,boundChild,datasetId},controls:{tabsId,tabComponent:tabs.headerTemplate.definitionId,tabContentIds:tabs.tabs.map(tab=>tab.contentNodeId),buttonId:button,buttonComponent,disclosureId,disclosureComponent,numericComponent,partComponent,partRootId:partRoot,numericId}};
}
if(process.argv[1]&&import.meta.url===pathToFileURL(process.argv[1]).href){
  const [url,bearer]=process.argv.slice(2);
  if(!url||!bearer)throw Error('Usage: node docs/examples/create-component-playground-gallery.mjs <server-url> <bearer>');
  console.log(await createComponentPlaygroundGallery(url,bearer));
}
