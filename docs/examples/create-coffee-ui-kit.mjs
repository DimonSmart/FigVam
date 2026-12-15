import { randomUUID as id } from 'node:crypto';
import { pathToFileURL } from 'node:url';
import { connection } from './create-collections-gallery.mjs';

export async function createCoffeeUiKit(url,bearer){
  const documentId=id(),mcp=await connection(url,bearer,documentId,'Coffee UI Kit');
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
  const assetId=id(),baseToken=id(),surfaceToken=id(),baseStyle=id(),priceStyle=id();
  await send('/assets/'+assetId+'?commandId='+id(),'PUT','<svg xmlns="http://www.w3.org/2000/svg" width="160" height="90" viewBox="0 0 160 90"><rect width="160" height="90" fill="#eadbc8"/><circle cx="80" cy="45" r="28" fill="#6b422d"/></svg>','image/svg+xml');
  revision=(await mcp.call('get_document')).structuredContent.revision;
  const color=(red,green,blue)=>({type:'color',red,green,blue,alpha:255});
  await command('add-token',{tokenId:baseToken,name:'Coffee / Cream',type:0,values:{Light:{expression:'literal',value:color(244,235,220)},Dark:{expression:'literal',value:color(65,48,38)}}});
  await command('add-token',{tokenId:surfaceToken,name:'Coffee / Card surface',type:0,values:{Light:{expression:'alias',tokenId:baseToken},Dark:{expression:'alias',tokenId:baseToken}}});
  await command('upsert-style',{expectedRevision:revision,style:{id:baseStyle,name:'Coffee / Price base',type:0,fields:{typography:{type:'typography',value:{type:'typography',fontFamily:'Arial',fontSize:18,fontWeight:700,lineHeight:1.2,letterSpacing:0}}}}});
  await command('upsert-style',{expectedRevision:revision,style:{id:priceStyle,name:'Coffee / Price',type:0,basedOnStyleId:baseStyle,fields:{textColor:color(160,94,45)}}});
  let operations=[];
  function op(command,args){operations.push({id:'step'+operations.length,command,arguments:args});}
  async function flush(){
    if(!operations.length)return;
    const result=(await mcp.call('execute_batch',{expectedRevision:revision,operations})).structuredContent;
    if(result?.revision!==revision+1)throw Error('Batch rejected: '+JSON.stringify(result));
    revision=result.revision;operations=[];
  }
  const pageId=id(),screenId=id();
  op('create_page',{pageId,name:'Coffee components'});
  op('create_screen',{pageId,screenId,name:'Library',width:1000,height:700});
  function node(parentId,kind,name,properties={}){const nodeId=id();op('create_node',{parentId,nodeId,kind,name,properties});return nodeId;}
  const geometry=(x,y,width,height)=>({x,y,width,height,widthMode:'Fixed',heightMode:'Fixed'});
  function label(parent,name,value,x,y,width=240){return node(parent,'Text',name,{...geometry(x,y,width,32),text:value,fontSize:15,textColor:'#352820'});}
  function definition(rootNodeId,name){const componentId=id();op('create_component',{componentId,rootNodeId,name,description:'Coffee UI Kit'});return componentId;}
  function instance(parentId,componentId,position,name){const nodeId=id();op('create_component_instance',{componentId,parentId,position,nodeId});op('rename_node',{nodeId,name});return nodeId;}
  const buttonRoot=node(screenId,'Frame','PrimaryButton',{...geometry(20,20,180,44),backgroundColor:'#A55C32',cornerRadius:8});
  const buttonText=label(buttonRoot,'Label','Add to cart',10,4,150),primaryButton=definition(buttonRoot,'PrimaryButton'),buttonParam=id();
  op('add_component_parameter',{definitionId:primaryButton,parameterId:buttonParam,name:'Label',type:'Text',defaultValue:{valueType:'text',value:'Add to cart'},nodeId:buttonText,property:'text'});
  op('add_component_variant',{definitionId:primaryButton,variantId:id(),name:'Selected',kind:'Selected',baseVariantId:null,parameterChanges:{[buttonParam]:{valueType:'text',value:'Added'}}});
  const ratingRoot=node(screenId,'Frame','Rating',{...geometry(220,20,180,36),layout:'Horizontal',gap:4});
  for(let i=0;i<5;i++)label(ratingRoot,'Star '+i,'★',0,0,24);
  const rating=definition(ratingRoot,'Rating');
  const priceRoot=node(screenId,'Frame','Price',{...geometry(420,20,180,36)});
  node(priceRoot,'Text','Price label',{...geometry(0,0,160,32),text:'€24.90',textStyle:{styleId:priceStyle}});
  const price=definition(priceRoot,'Price');
  const favoriteRoot=node(screenId,'Frame','FavoriteButton',{...geometry(620,20,180,44)});
  const favoriteControl=node(favoriteRoot,'Button','Favorite',{...geometry(0,0,170,40),text:'Favorite'});
  const favorite=definition(favoriteRoot,'FavoriteButton');
  const cardRoot=node(screenId,'Frame','ProductCard',{...geometry(20,100,320,460),layout:'Vertical',gap:8,paddingTop:12,paddingLeft:12,backgroundColor:{tokenId:surfaceToken},cornerRadius:10});
  const title=label(cardRoot,'Product title','Espresso beans',0,0,280);
  node(cardRoot,'Image','Coffee image',{...geometry(0,0,280,140),asset:{assetId}});
  instance(cardRoot,rating,2,'Product rating');instance(cardRoot,price,3,'Product price');
  instance(cardRoot,primaryButton,4,'Add to cart');instance(cardRoot,favorite,5,'Favorite');
  const slot=node(cardRoot,'Frame','Content',{...geometry(0,0,280,32),layout:'Horizontal'});
  const productCard=definition(cardRoot,'ProductCard'),parameterId=id(),variantId=id(),slotId=id();
  op('add_component_parameter',{definitionId:productCard,parameterId,name:'Title',type:'Text',defaultValue:{valueType:'text',value:'Espresso beans'},nodeId:title,property:'text'});
  op('add_component_slot',{definitionId:productCard,slotId,name:'Content',containerNodeId:slot});
  op('add_component_variant',{definitionId:productCard,variantId,name:'Featured',kind:'Selected',baseVariantId:null,parameterChanges:{[parameterId]:{valueType:'text',value:'Featured espresso'}}});
  const numericId=node(screenId,'NumericInput','Quantity',{...geometry(400,100,240,45),minimum:0,maximum:20,step:1,value:1});
  const numericTemplate=id();op('create_default_control_template',{nodeId:numericId,componentId:numericTemplate});
  await flush();
  const variableId=id();
  await command('create-variable',{expectedRevision:revision,variable:{id:variableId,name:'Favorite count',type:2,initialValue:{type:2,number:0},allowNull:false}});
  await command('create-scenario',{expectedRevision:revision,scenario:{id:id(),screenId,nodeId:favoriteControl,event:0,actions:[{type:'setVariable',variableId,expression:{type:'literal',value:{type:2,number:1}}}]}});
  return {documentId,revision,productCard,numericTemplate,rating,price,favorite,primaryButton,parameterId,variantId,slotId,assetId,baseToken,surfaceToken,baseStyle,priceStyle,variableId};
}
if(process.argv[1]&&import.meta.url===pathToFileURL(process.argv[1]).href){
  const [url,bearer]=process.argv.slice(2);
  if(!url||!bearer)throw Error('Usage: node docs/examples/create-coffee-ui-kit.mjs <server-url> <bearer>');
  console.log(await createCoffeeUiKit(url,bearer));
}
