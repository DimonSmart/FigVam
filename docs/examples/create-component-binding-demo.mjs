import { randomUUID as id } from 'node:crypto';
import { pathToFileURL } from 'node:url';
import { connection } from './create-collections-gallery.mjs';

export async function createComponentBindingDemo(url, bearer) {
  const documentId=id(), mcp=await connection(url,bearer,documentId,'StoryCard — Parameter Binding');
  let revision=(await mcp.call('get_document')).structuredContent.revision;
  let operations=[];
  function op(command,args){operations.push({id:'step'+operations.length,command,arguments:args});}
  async function flush(){
    const result=(await mcp.call('execute_batch',{expectedRevision:revision,operations})).structuredContent;
    if(result?.revision!==revision+1)throw Error('Batch rejected: '+JSON.stringify(result));
    revision=result.revision;operations=[];
  }
  const pageId=id(),library=id(),screen=id(),datasetId=id(),componentId=id(),titleParam=id(),excerptParam=id(),selected=id(),draft=id(),original=id();
  const geometry=(x,y,width,height)=>({x,y,width,height,widthMode:'Fixed',heightMode:'Fixed'});
  const node=(parentId,kind,name,properties)=>{const nodeId=id();op('create_node',{parentId,nodeId,kind,name,properties});return nodeId;};
  const field=(name,expectedType='String')=>({path:[{type:'property',name}],operation:'Value',expectedType});
  const item=name=>({type:'itemValue',parent:false,binding:field(name)});
  const variable=variableId=>({type:'variable',variableId});
  const literal=string=>({type:'literal',value:{type:'String',string}});
  const set=(variableId,expression)=>({type:'setVariable',variableId,expression});
  const bind=(nodeId,property,expression)=>op('set_property_binding',{nodeId,property,expression});
  const click=(nodeId,actions)=>op('create_scenario',{screenId:screen,nodeId,event:'Click',actions});
  const text=(parent,name,value,x,y,w,h,extra={})=>node(parent,'Text',name,{...geometry(x,y,w,h),text:value,...extra});
  const button=(parent,name,x,y,w)=>node(parent,'Button',name,{...geometry(x,y,w,36),text:name});
  const reset=nodeId=>({type:'resetControlValue',nodeId});
  op('create_page',{pageId,name:'Component binding demo'});
  op('create_screen',{pageId,screenId:library,name:'StoryCard definition',width:720,height:300});
  op('create_screen',{pageId,screenId:screen,name:'Story editor',width:1440,height:900});
  const root=node(library,'Frame','StoryCard',{...geometry(20,20,440,108),layout:'Vertical',gap:6,paddingTop:8,paddingLeft:12,backgroundColor:'#F1F5F9',cornerRadius:8});
  const title=text(root,'Title','Untitled story',0,0,410,36,{fontSize:20,fontWeight:'Bold'});
  const excerpt=text(root,'Excerpt','No excerpt',0,0,410,44,{fontSize:14});
  op('create_component',{componentId,rootNodeId:root,name:'StoryCard',description:'Reusable story title and excerpt'});
  op('add_component_parameter',{definitionId:componentId,parameterId:titleParam,name:'Title',type:'Text',defaultValue:{valueType:'text',value:'Untitled story'},nodeId:title,property:'text'});
  op('add_component_parameter',{definitionId:componentId,parameterId:excerptParam,name:'Excerpt',type:'Text',defaultValue:{valueType:'text',value:'No excerpt'},nodeId:excerpt,property:'text'});
  await flush();
  const rows=[{id:'one',title:'Compiler update',excerpt:'A faster build pipeline'},{id:'two',title:'Local AI',excerpt:'New on-device models'},{id:'three',title:'Database news',excerpt:'A new indexing technique'}];
  op('create_dataset',{datasetId,name:'Stories',fixtureJson:JSON.stringify({rows})});
  for(const [variableId,name] of [[selected,'Selected story key'],[draft,'Draft title'],[original,'Original title']])
    op('create_variable',{variable:{id:variableId,name,type:'String',initialValue:{type:'String',string:''}}});
  const body=node(screen,'Frame','Workspace',{...geometry(20,20,1400,860),widthMode:'Fill',heightMode:'Fill',layout:'Horizontal',gap:24});
  const list=node(body,'Frame','Stories',{width:560,widthMode:'Fixed',heightMode:'Fill',layout:'Vertical',gap:12});
  text(list,'List heading','News stories',0,0,500,40,{fontSize:25,fontWeight:'Bold'});
  const owner=node(list,'Frame','Story collection',{width:540,height:650,layout:'Vertical',gap:10});
  const template=node(owner,'Frame','Story item',{width:540,height:108,layout:'Horizontal',gap:8});
  const anchor=id();op('create_component_instance',{componentId,parentId:template,position:0,nodeId:anchor});
  const choose=button(template,'Edit',0,0,80);
  const empty=text(owner,'Empty','No stories',0,0,500,36);
  op('set_repeater',{nodeId:owner,repeater:{datasetId,items:field('rows','Array'),templateNodeId:template,emptyViewNodeId:empty,itemKey:'id',bindings:[]}});
  bind(anchor,'parameter:'+titleParam,item('title'));
  bind(anchor,'parameter:'+excerptParam,item('excerpt'));
  const panel=node(body,'Frame','Edit panel',{widthMode:'Fill',heightMode:'Fill',layout:'Vertical',gap:16});
  text(panel,'Editor heading','Edit selected story',0,0,400,40,{fontSize:24,fontWeight:'Bold'});
  const input=node(panel,'TextInput','Title',{widthMode:'Fill',height:40,value:'',placeholder:'Select a story'});
  bind(input,'value',variable(draft));
  const buttons=node(panel,'Frame','Actions',{widthMode:'Fill',height:40,layout:'Horizontal',gap:12});
  const save=button(buttons,'Save',0,0,120),cancel=button(buttons,'Cancel',0,0,120);
  click(choose,[set(selected,{type:'itemMetadata',field:'Key'}),set(original,item('title')),set(draft,item('title')),reset(input)]);
  click(cancel,[set(draft,variable(original)),reset(input)]);
  click(save,[{type:'collectionAction',repeaterId:owner,operation:'UpdateItem',target:'ExplicitKey',expression:variable(selected),changes:[{path:[{type:'property',name:'title'}],expression:{type:'controlValue',nodeId:input}}]},set(original,{type:'controlValue',nodeId:input}),set(draft,variable(original)),reset(input)]);
  await flush();
  return {documentId,screen,componentId,owner,anchor,titleParam,excerptParam,title,excerpt,input,choose,save,cancel,revision,mcp};
}

if(process.argv[1]&&import.meta.url===pathToFileURL(process.argv[1]).href){
  const [url,bearer]=process.argv.slice(2);
  if(!url||!bearer)throw Error('Usage: node docs/examples/create-component-binding-demo.mjs <server-url> <bearer>');
  const {mcp,...result}=await createComponentBindingDemo(url,bearer);
  console.log(JSON.stringify(result,null,2));
}
