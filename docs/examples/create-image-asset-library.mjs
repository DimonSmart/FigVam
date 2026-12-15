import { randomUUID as id } from 'node:crypto';
import { readFile,readdir } from 'node:fs/promises';
import { join,extname,basename } from 'node:path';
import { pathToFileURL } from 'node:url';
import { connection } from './create-collections-gallery.mjs';

// Optional product-photo directory supplies real JPEG/PNG/WebP input without
// network dependencies. The deterministic fallback is a vector product drawing.
export async function createImageAssetLibrary(url,bearer,{photoDirectory,nearLimit=false}={}){
  const documentId=id(),mcp=await connection(url,bearer,documentId,'Image Asset Library');
  const base='/api/v1/documents/'+documentId,headers={Authorization:'Bearer '+bearer};
  async function send(path,method,body,contentType='application/json'){
    const response=await fetch(new URL(base+path,url),{method,headers:{...headers,'Content-Type':contentType},body:body===undefined?undefined:contentType==='application/json'?JSON.stringify(body):body});
    if(!response.ok)throw Error(method+' '+path+' '+response.status+': '+await response.text());
    return response;
  }
  async function catalog(){return (await send('/assets','GET')).json();}
  async function upload(name,mime,bytes){
    const assetId=id();
    await send('/assets/'+assetId+'?'+new URLSearchParams({commandId:id(),name}),'PUT',bytes,mime);
    return assetId;
  }
  const colors=['#B57C58','#365D77','#738C5B','#E2B862','#755E92','#1E8492'];
  const images=[];
  for(let i=0;i<30;i++){
    const category=['Products/Coffee','Brand/Logos','Icons/Navigation','Backgrounds/Hero','Icons/Status'][i%5];
    const w=80+i*7,h=48+i*3;
    const svg='<svg xmlns="http://www.w3.org/2000/svg" width="'+w+'" height="'+h+'" viewBox="0 0 '+w+' '+h+'"><rect width="'+w+'" height="'+h+'" rx="6" fill="'+colors[i%6]+'"/><circle cx="'+w/2+'" cy="'+h/2+'" r="'+h/4+'" fill="#fff" opacity=".8"/><path d="M'+w/3+' '+h/2+'h'+w/3+'" stroke="#374151" stroke-width="3"/>'+ (i===29?'<circle cx="10" cy="10" r="6" fill="white"><animate attributeName="opacity" values="1;0.2;1" dur="1s" repeatCount="indefinite"/></circle>':'')+'</svg>';
    images.push(await upload(category+'/Sample '+String(i+1).padStart(2,'0'),'image/svg+xml',svg));
  }
  // Mixed-format deterministic fixtures used by the automated acceptance scenario.
  const formats=[
    ['Backgrounds/Transparent sample','image/png','iVBORw0KGgoAAAANSUhEUgAAAAIAAAABCAIAAAB7QOjdAAAAD0lEQVR4nGP4z8DA8J8BAAf/Af8Bf4mnAAAAAElFTkSuQmCC'],
    ['Icons/Status/Animated sample','image/gif','R0lGODlhAgACAIEAAP8AAAAAAAAAAAAAACH/C05FVFNDQVBFMi4wAwEAAAAh+QQAMgAAACwAAAAAAgACAAAIBgABCAQQEAAh+QQBMgABACwAAAAAAgACAIEAAP8AAAAAAAAAAAAIBgABCAQQEAA7'],
    ['Icons/Status/Animated APNG','image/apng','iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAIAAAD91JpzAAAACGFjVEwAAAACAAAAAPONk3AAAAAaZmNUTAAAAAAAAAACAAAAAgAAAAAAAAAAAAEAAgAA5keNuAAAABZJREFUeJxj/M/AwMDAwMTAwMDAwAAADR0BA2rCm+kAAAAaZmNUTAAAAAEAAAACAAAAAgAAAAAAAAAAAAEAAgAAfTRnbAAAABpmZEFUAAAAAnicY2Rg+M/AwMDEwMDAwMAAAAsfAQM5oA0PAAAAAElFTkSuQmCC'],
    ['Products/Animated WebP','image/webp','UklGRsQAAABXRUJQVlA4WAoAAAACAAAAAQAAAQAAQU5JTQYAAAAAAAAAAABBTk1GSgAAAAAAAAAAAAEAAAEAAPQBAAJWUDggMgAAADABAJ0BKgIAAgABQCYloAADcAD+8ut///mwP/bz/wR6Af//0uD//pcH//S4P/SkAAAAQU5NRkYAAAAAAAAAAAABAAABAAD0AQAAVlA4IC4AAAA0AQCdASoCAAIAAAAmJaAAA3AA/vtV4///S4P/+lwf/9Lg/9Lg//rV5Vesq6AA']
  ];
  for(const [name,mime,encoded] of formats)images.push(await upload(name,mime,Buffer.from(encoded,'base64')));
  // Original photo assets are supplied by the caller so the example does not depend on third-party URLs.
  if(photoDirectory){
    const types={'.jpg':'image/jpeg','.jpeg':'image/jpeg','.png':'image/png','.webp':'image/webp','.gif':'image/gif'};
    for(const file of (await readdir(photoDirectory)).sort().slice(0,20)){
      const extension=extname(file).toLowerCase();if(!types[extension])continue;
      images.push(await upload('Products/Photos/'+basename(file,extension),types[extension],await readFile(join(photoDirectory,file))));
    }
  }
  let revision=(await catalog()).revision;
  const ops=[],op=(command,args)=>ops.push({id:'step'+ops.length,command,arguments:args});
  const pageId=id(),screenId=id(),componentId=id(),datasetId=id(),parameterId=id();
  op('create_page',{pageId,name:'Gallery'});op('create_screen',{pageId,screenId,name:'Product catalogue',width:1000,height:700});
  const geom=(x,y,width,height)=>({x,y,width,height,widthMode:'Fixed',heightMode:'Fixed'});
  const node=(parentId,kind,name,properties)=>{const nodeId=id();op('create_node',{parentId,nodeId,kind,name,properties});return nodeId;};
  const source=node(screenId,'Frame','Product card',geom(20,20,300,200));
  const photo=node(source,'Image','Component photo',{...geom(0,0,280,140),asset:{assetId:images[0]}});
  op('create_component',{componentId,rootNodeId:source,name:'Product/Card',description:'Shared image'});
  op('add_component_parameter',{definitionId:componentId,parameterId,name:'Image',type:'Asset',defaultValue:{valueType:'asset',assetId:images[0]},nodeId:photo,property:'asset'});
  const direct=node(screenId,'Image','Direct image',{...geom(340,20,280,140),asset:{assetId:images[0]}});
  const instance=id();op('create_component_instance',{componentId,parentId:screenId,position:2,nodeId:instance});
  const owner=node(screenId,'Frame','Products',{...geom(20,250,900,400),layout:'Horizontal',gap:12});
  const row=node(owner,'Frame','Record template',geom(0,0,260,200));
  const item=node(row,'Image','Dataset image',{...geom(0,0,240,160),asset:{assetId:images[0]}});
  const empty=node(owner,'Text','Empty',{...geom(0,0,260,40),text:'No products'});
  const rows=images.slice(0,8).map((assetId,i)=>({id:'product'+i,image:{assetId}}));
  op('create_dataset',{datasetId,name:'Products',fixtureJson:JSON.stringify({rows})});
  const field=(name,expectedType)=>({path:[{type:'property',name}],operation:'Value',expectedType});
  op('set_repeater',{nodeId:owner,repeater:{datasetId,items:field('rows','Array'),templateNodeId:row,emptyViewNodeId:empty,itemKey:'id',bindings:[{nodeId:item,property:'asset',binding:field('image','Object')}],view:{pageSize:3},useParentItem:false}});
  const batch=(await mcp.call('execute_batch',{expectedRevision:revision,operations:ops})).structuredContent;
  if(batch.revision!==revision+1)throw Error('Batch rejected: '+JSON.stringify(batch));revision=batch.revision;
  const original=await (await send('/assets/'+images[0]+'?revision='+revision,'GET')).arrayBuffer();
  const usages=await (await send('/assets/'+images[0]+'/usages?revision='+revision,'GET')).json();
  if(usages.usages.length<3)throw Error('Expected direct, component and fixture usages');
  const replacement='<svg xmlns="http://www.w3.org/2000/svg" width="160" height="90"><rect width="160" height="90" fill="#087f5b"/></svg>';
  await send('/assets/'+images[0]+'?'+new URLSearchParams({commandId:id(),replace:'true',expectedRevision:String(revision)}),'PUT',replacement,'image/svg+xml');
  const historical=await (await send('/assets/'+images[0]+'?revision='+revision,'GET')).arrayBuffer();
  if(!Buffer.from(original).equals(Buffer.from(historical)))throw Error('Historical image content changed');
  if(nearLimit){
    for(let i=images.length;i<250;i++)images.push(await upload('Stress/Group '+Math.floor(i/20)+'/Icon '+i,'image/svg+xml','<svg xmlns="http://www.w3.org/2000/svg" width="64" height="64"><rect width="64" height="64" fill="'+colors[i%6]+'"/><text x="4" y="32">'+i+'</text></svg>'));
  }
  return {documentId,screenId,componentId,datasetId,direct,instance,assets:images,usageCount:usages.usages.length,revision:(await catalog()).revision};
}
if(process.argv[1]&&import.meta.url===pathToFileURL(process.argv[1]).href){
  const [url,bearer,photoDirectory]=process.argv.slice(2);
  if(!url||!bearer)throw Error('Usage: node docs/examples/create-image-asset-library.mjs <server-url> <bearer> [product-photo-directory] [--near-limit]');
  console.log(await createImageAssetLibrary(url,bearer,{photoDirectory:photoDirectory==='--near-limit'?undefined:photoDirectory,nearLimit:process.argv.includes('--near-limit')}));
}
