import { randomUUID as id } from 'node:crypto';
import { pathToFileURL } from 'node:url';
import { connection } from './create-collections-gallery.mjs';

export async function createComponentLifecycleGallery(url,bearer) {
  const documentId=id(), mcp=await connection(url,bearer,documentId,'Component Lifecycle Gallery');
  let revision=(await mcp.call('get_document')).structuredContent.revision;
  let operations=[];
  function op(command,args){operations.push({id:'step'+operations.length,command,arguments:args});}
  async function flush(){
    if(!operations.length)return;
    const result=(await mcp.call('execute_batch',{expectedRevision:revision,operations})).structuredContent;
    if(result?.revision!==revision+1)throw Error('Batch rejected: '+JSON.stringify(result));
    revision=result.revision;operations=[];
  }
  const pageId=id();op('create_page',{pageId,name:'Component Lifecycle Gallery'});
  function screen(name){const screenId=id();op('create_screen',{pageId,screenId,name,width:900,height:620});return screenId;}
  function node(parentId,kind,name,properties={}){const nodeId=id();op('create_node',{parentId,nodeId,kind,name,properties});return nodeId;}
  const geometry=(x,y,width,height)=>({x,y,width,height,widthMode:'Fixed',heightMode:'Fixed'});
  function label(parent,name,value,x,y,width=850){return node(parent,'Text',name,{...geometry(x,y,width,42),text:value,fontSize:15,textColor:'#263449'});}
  function instance(parentId,componentId,position,name){const nodeId=id();op('create_component_instance',{componentId,parentId,position,nodeId});if(name)op('rename_node',{nodeId,name});return nodeId;}
  function definition(rootNodeId,name){const componentId=id();op('create_component',{componentId,rootNodeId,name,description:'Lifecycle demonstration'});return componentId;}
  function card(parent,name,x,y,color){
    const root=node(parent,'Frame',name,{...geometry(x,y,300,120),layout:'Vertical',gap:6,paddingTop:10,paddingLeft:12,backgroundColor:color,cornerRadius:8});
    const title=label(root,'Title','Product card',0,0,260);
    const slot=node(root,'Frame','Content',{width:260,height:40,layout:'Horizontal'});
    const componentId=definition(root,name),parameterId=id(),slotId=id(),variantId=id();
    op('add_component_parameter',{definitionId:componentId,parameterId,name:'Title',type:'Text',defaultValue:{valueType:'text',value:'Product card'},nodeId:title,property:'text'});
    op('add_component_slot',{definitionId:componentId,slotId,name:'Content',containerNodeId:slot});
    op('add_component_variant',{definitionId:componentId,variantId,name:'Featured',kind:'Selected',baseVariantId:null,parameterChanges:{[parameterId]:{valueType:'text',value:'Featured product'}}});
    return {componentId,rootNodeId:root,parameterId,slotId,variantId};
  }
  const library=screen('01 — Source definitions');
  label(library,'Instructions','Use Gallery / Card as source and Gallery / Card v2 as compatible replacement.',20,10);
  const a=card(library,'Gallery / Card',20,90,'#E0E7FF');
  const b=card(library,'Gallery / Card v2',350,90,'#D1FAE5');
  const outer=node(library,'Frame','Nested card',{...geometry(20,250,350,180),layout:'Vertical'});
  const nested=instance(outer,a.componentId,0,'Nested card item'),container=definition(outer,'Gallery / Nested card');
  await flush();

  const ordinary=screen('02 — Instance overrides and slots');
  label(ordinary,'Instructions','Select the first card: edit Title, switch Featured, reset overrides, inspect Content.',20,10);
  const row=node(ordinary,'Frame','Cards',{...geometry(20,80,850,220),layout:'Horizontal',gap:20});
  const first=instance(row,a.componentId,0,'Espresso Pro instance'),inherited=instance(row,a.componentId,1,'Inherited card');
  op('set_instance_variant',{nodeId:first,variantId:a.variantId});
  op('set_instance_parameter',{nodeId:first,parameterId:a.parameterId,value:{valueType:'text',value:'Espresso Pro'}});
  const child=label(first,'Supplied content','In stock',0,0,200);
  op('set_component_slot_content',{nodeId:first,slotId:a.slotId,contentNodeIds:[child]});
  const nestedScreen=screen('03 — Direct and indirect usage');
  label(nestedScreen,'Instructions','Find usages of Gallery / Card; compare direct references with indirect Nested card.',20,10);
  instance(nestedScreen,container,1,'Indirect card');
  await flush();

  const collection=screen('04 — Collection references');
  label(collection,'Instructions','The component is referenced once in a saved item template, not once per fixture row.',20,10);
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
  const controls=screen('05 — Control template references');
  label(controls,'Instructions','Find uses of the Button, Select and TabControl templates; navigate to each control.',20,10);
  const button=node(controls,'Button','Custom button',{...geometry(20,80,200,45),text:'Buy now'});
  const buttonComponent=id();op('create_default_control_template',{nodeId:button,componentId:buttonComponent});
  const disclosureId=node(controls,'Select','Disclosure selector',{...geometry(530,80,260,45),value:'coffee',options:'coffee=Coffee\ntea=Tea',placeholder:'Choose a drink'});
  const disclosureComponent=id();op('create_default_control_template',{nodeId:disclosureId,componentId:disclosureComponent});
  const tabsId=node(controls,'TabControl','Product tabs',{...geometry(20,210,800,370)});
  const numericId=node(controls,'NumericInput','Custom quantity',{...geometry(250,80,240,45)});
  const numericComponent=id();op('create_default_control_template',{nodeId:numericId,componentId:numericComponent});
  const partRoot=node(library,'Frame','Increment part',{...geometry(420,250,42,42),backgroundColor:'#D1FAE5',cornerRadius:8});
  label(partRoot,'Increment symbol','+',4,0,34);
  const partComponent=definition(partRoot,'Gallery / Increment part');
  op('set_control_template_roles',{componentId:partComponent,controlTemplateRoles:{controlKind:'NumericInput',roles:{[partRoot]:'Increment'}}});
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
  op('set_control_template',{nodeId:numericId,controlTemplate:{...numeric,partTemplates:{...numeric.partTemplates,Increment:{assignment:{definitionId:partComponent,contextBindings:{},stateVariants:[]},parameterOverrides:{}}}}});
  await flush();

  const destructive=screen('06 — Replace, detach and delete');
  label(destructive,'Instructions','Replace a selected Gallery / Card with Card v2. Map Title, Featured and Content.',20,10);
  const examples=node(destructive,'Frame','Replace or detach',{...geometry(20,85,850,180),layout:'Horizontal',gap:20});
  instance(examples,a.componentId,0);instance(examples,a.componentId,1);
  label(destructive,'Undo instructions','Detach the second card; confirm appearance is retained. Undo and redo the operation.',20,310);
  label(destructive,'Deletion instructions','Deleting a referenced definition must be blocked or offer a safe resolution. Use Undo.',20,365);
  await flush();
  return {documentId,pageId,revision,screens:{library,ordinary,nested:nestedScreen,collection,controls,destructive},source:a.componentId,rootNodeId:a.rootNodeId,replacement:b.componentId,parameterId:a.parameterId,variantId:a.variantId,slotId:a.slotId,first,inherited,child,collection:{owner,template,empty,header,boundChild,datasetId},controls:{tabsId,tabComponent:tabs.headerTemplate.definitionId,tabContentIds:tabs.tabs.map(tab=>tab.contentNodeId),buttonId:button,buttonComponent,disclosureId,disclosureComponent,numericComponent,partComponent,partRootId:partRoot,numericId}};
}
if(process.argv[1]&&import.meta.url===pathToFileURL(process.argv[1]).href){
  const [url,bearer]=process.argv.slice(2);
  if(!url||!bearer)throw Error('Usage: node docs/examples/create-component-lifecycle-gallery.mjs <server-url> <bearer>');
  console.log(await createComponentLifecycleGallery(url,bearer));
}
