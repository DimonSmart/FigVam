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
  function instance(parentId,componentId,position){const nodeId=id();op('create_component_instance',{componentId,parentId,position,nodeId});return nodeId;}
  function definition(rootNodeId,name){const componentId=id();op('create_component',{componentId,rootNodeId,name,description:'Lifecycle demonstration'});return componentId;}
  function card(parent,name,x,y,color){
    const root=node(parent,'Frame',name,{...geometry(x,y,300,120),layout:'Vertical',gap:6,paddingTop:10,paddingLeft:12,backgroundColor:color,cornerRadius:8});
    const title=label(root,'Title','Product card',0,0,260);
    const slot=node(root,'Frame','Content',{width:260,height:40,layout:'Horizontal'});
    const componentId=definition(root,name),parameterId=id(),slotId=id(),variantId=id();
    op('add_component_parameter',{definitionId:componentId,parameterId,name:'Title',type:0,defaultValue:{valueType:'text',value:'Product card'},nodeId:title,property:'text'});
    op('add_component_slot',{definitionId:componentId,slotId,name:'Content',containerNodeId:slot});
    op('add_component_variant',{definitionId:componentId,variantId,name:'Featured',kind:3,baseVariantId:null,parameterChanges:{[parameterId]:{valueType:'text',value:'Featured product'}}});
    return {componentId,parameterId,slotId,variantId};
  }
  const library=screen('01 — Source definitions');
  label(library,'Instructions','Use Gallery / Card as source and Gallery / Card v2 as compatible replacement.',20,10);
  const a=card(library,'Gallery / Card',20,90,'#E0E7FF');
  const b=card(library,'Gallery / Card v2',350,90,'#D1FAE5');
  const outer=node(library,'Frame','Nested card',{...geometry(20,250,350,180),layout:'Vertical'});
  const nested=instance(outer,a.componentId,0),container=definition(outer,'Gallery / Nested card');
  await flush();

  const ordinary=screen('02 — Instance overrides and slots');
  label(ordinary,'Instructions','Select the first card: edit Title, switch Featured, reset overrides, inspect Content.',20,10);
  const row=node(ordinary,'Frame','Cards',{...geometry(20,80,850,220),layout:'Horizontal',gap:20});
  const first=instance(row,a.componentId,0);instance(row,a.componentId,1);
  op('set_instance_variant',{nodeId:first,variantId:a.variantId});
  op('set_instance_parameter',{nodeId:first,parameterId:a.parameterId,value:{valueType:'text',value:'Espresso Pro'}});
  const child=label(first,'Supplied content','In stock',0,0,200);
  op('set_component_slot_content',{nodeId:first,slotId:a.slotId,contentNodeIds:[child]});
  const nestedScreen=screen('03 — Direct and indirect usage');
  label(nestedScreen,'Instructions','Find usages of Gallery / Card; compare direct references with indirect Nested card.',20,10);
  instance(nestedScreen,container,1);
  await flush();

  const collection=screen('04 — Collection references');
  label(collection,'Instructions','The component is referenced once in a saved item template, not once per fixture row.',20,10);
  const owner=node(collection,'Frame','Products',{...geometry(20,80,850,450),layout:'Vertical',gap:10});
  const template=node(owner,'Frame','Item template',{width:320,height:140,layout:'Vertical'});
  instance(template,a.componentId,0);
  const empty=label(owner,'Empty view','No products',0,0,300);
  const datasetId=id();op('create_dataset',{datasetId,name:'Products',fixtureJson:JSON.stringify({rows:[{id:1},{id:2},{id:3}]})});
  op('set_repeater',{nodeId:owner,repeater:{datasetId,items:{path:[{type:'property',name:'rows'}],operation:'Value',expectedType:'Array'},templateNodeId:template,emptyViewNodeId:empty,itemKey:'id',bindings:[]}});
  const controls=screen('05 — Control template references');
  label(controls,'Instructions','Find uses of the generated Button and TabControl templates; navigate to the control.',20,10);
  const button=node(controls,'Button','Custom button',{...geometry(20,80,200,45),text:'Buy now'});
  op('create_default_control_template',{nodeId:button,componentId:id()});
  node(controls,'TabControl','Product tabs',{...geometry(20,150,800,400)});
  await flush();

  const destructive=screen('06 — Replace, detach and delete');
  label(destructive,'Instructions','Replace a selected Gallery / Card with Card v2. Map Title, Featured and Content.',20,10);
  const examples=node(destructive,'Frame','Replace or detach',{...geometry(20,85,850,180),layout:'Horizontal',gap:20});
  instance(examples,a.componentId,0);instance(examples,a.componentId,1);
  label(destructive,'Undo instructions','Detach the second card; confirm appearance is retained. Undo and redo the operation.',20,310);
  label(destructive,'Deletion instructions','Deleting a referenced definition must be blocked or offer a safe resolution. Use Undo.',20,365);
  await flush();
  return {documentId,revision,source:a.componentId,replacement:b.componentId};
}
if(process.argv[1]&&import.meta.url===pathToFileURL(process.argv[1]).href){
  const [url,bearer]=process.argv.slice(2);
  if(!url||!bearer)throw Error('Usage: node docs/examples/create-component-lifecycle-gallery.mjs <server-url> <bearer>');
  console.log(await createComponentLifecycleGallery(url,bearer));
}
