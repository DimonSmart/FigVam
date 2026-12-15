import { randomUUID as id,createHash } from 'node:crypto';
import { crc32 } from 'node:zlib';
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
    ['Icons/Status/Transparent cup','image/png','iVBORw0KGgoAAAANSUhEUgAAAEAAAABACAYAAACqaXHeAAABYElEQVR4nO2auw3CMBCGDWIAOmoqxAwU9IzEAIxEn4IZEBU1HRtAFck6+XFOzj5z/F+JgvPfh58hzgEAAAAAAAD+kUWNRg/bzWfK927PV5U8KYpueD7tgoUN97dIGMpxvw5+frk+xESxG6LF1yo6BpUhJYHViF9868IpvggJCcvcBT0VTzPEhmQJSQG9FT8iKSHbA6wDAdwLY0uSBpJZkrNoaHxpzwWc4ktWh2IBI9r7AA4cEZMF+LTeCZaQkyAigDJVSK15JiWhioDW0AJDuWMSTC6DoWJjP6ZJAc7xVwKzAriYFsCZG0wL4AAB2gG0gQDtANpAgHaAmtBlL7Q5Mi2Ag1kB3IOcSQElp0ETx+EcqYORyR7gkzsVmhbAORKvWgRpTclTYRMC5vxJanoIcIAA7QDaQIB2AG2SAiRfRqrF3IzZHtCzhCbvCEndSBqpTOw5oCcJPWUBAAAAAAC/yhfd0oEP/zckagAAAABJRU5ErkJggg=='],
    ['Icons/Status/Animated sample','image/gif','R0lGODlhAgACAIEAAP8AAAAAAAAAAAAAACH/C05FVFNDQVBFMi4wAwEAAAAh+QQAMgAAACwAAAAAAgACAAAIBgABCAQQEAAh+QQBMgABACwAAAAAAgACAIEAAP8AAAAAAAAAAAAIBgABCAQQEAA7'],
    ['Icons/Status/Animated APNG','image/apng','iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAIAAAD91JpzAAAACGFjVEwAAAACAAAAAPONk3AAAAAaZmNUTAAAAAAAAAACAAAAAgAAAAAAAAAAAAEAAgAA5keNuAAAABZJREFUeJxj/M/AwMDAwMTAwMDAwAAADR0BA2rCm+kAAAAaZmNUTAAAAAEAAAACAAAAAgAAAAAAAAAAAAEAAgAAfTRnbAAAABpmZEFUAAAAAnicY2Rg+M/AwMDEwMDAwMAAAAsfAQM5oA0PAAAAAElFTkSuQmCC'],
    ['Products/Animated WebP','image/webp','UklGRsQAAABXRUJQVlA4WAoAAAACAAAAAQAAAQAAQU5JTQYAAAAAAAAAAABBTk1GSgAAAAAAAAAAAAEAAAEAAPQBAAJWUDggMgAAADABAJ0BKgIAAgABQCYloAADcAD+8ut///mwP/bz/wR6Af//0uD//pcH//S4P/SkAAAAQU5NRkYAAAAAAAAAAAABAAABAAD0AQAAVlA4IC4AAAA0AQCdASoCAAIAAAAmJaAAA3AA/vtV4///S4P/+lwf/9Lg/9Lg//rV5Vesq6AA']
  ];
  for(const [name,mime,encoded] of formats)images.push(await upload(name,mime,Buffer.from(encoded,'base64')));
  // Coffee cup photo: Rachel Michetti / Pikolo Espresso Bar, CC0.
  // Source: scikit-image data.coffee(); resized to 120x80 for the test fixture.
  const coffeePhoto=await upload('Products/Photos/Espresso','image/jpeg',Buffer.from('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','base64'));
  images.push(coffeePhoto);
  // Additional original photo assets are supplied by the caller so the example does not depend on third-party URLs.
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
  const rows=[images[0],coffeePhoto,...images.slice(1,7)].map((assetId,i)=>({id:'product'+i,image:{assetId}}));
  op('create_dataset',{datasetId,name:'Products',fixtureJson:JSON.stringify(rows)});
  const field=(name,expectedType)=>({path:[{type:'property',name}],operation:'Value',expectedType});
  op('set_repeater',{nodeId:owner,repeater:{datasetId,items:{path:[],operation:'Value',expectedType:'Array'},templateNodeId:row,emptyViewNodeId:empty,itemKey:'id',bindings:[{nodeId:item,property:'asset',binding:field('image','Object')}],view:{pageSize:3},useParentItem:false}});
  const batch=(await mcp.call('execute_batch',{expectedRevision:revision,operations:ops})).structuredContent;
  if(batch.revision!==revision+1)throw Error('Batch rejected: '+JSON.stringify(batch));revision=batch.revision;
  const original=await (await send('/assets/'+images[0]+'?revision='+revision,'GET')).arrayBuffer();
  const usages=await (await send('/assets/'+images[0]+'/usages?revision='+revision,'GET')).json();
  if(usages.usages.length<3)throw Error('Expected direct, component and fixture usages');
  const replacement='<svg xmlns="http://www.w3.org/2000/svg" width="160" height="90"><rect width="160" height="90" fill="#087f5b"/></svg>';
  await send('/assets/'+images[0]+'?'+new URLSearchParams({commandId:id(),replace:'true',expectedRevision:String(revision)}),'PUT',replacement,'image/svg+xml');
  const historical=await (await send('/assets/'+images[0]+'?revision='+revision,'GET')).arrayBuffer();
  if(!Buffer.from(original).equals(Buffer.from(historical)))throw Error('Historical image content changed');
  const stressDocumentId=nearLimit?await createNearLimitImageLibrary(url,bearer):undefined;
  return {documentId,screenId,componentId,datasetId,direct,instance,stressDocumentId,assets:images,usageCount:usages.usages.length,revision:(await catalog()).revision};
}
// Store-only ZIP, using Node's built-in CRC32. Keep near-limit acceptance to a
// single validated document import instead of hundreds of individually throttled writes.
function container(files){
  const local=[],central=[];let offset=0;
  for(const [name,bytes] of files){
    const path=Buffer.from(name),crc=crc32(bytes);
    const header=Buffer.alloc(30);header.writeUInt32LE(0x04034b50);header.writeUInt16LE(20,4);header.writeUInt16LE(33,12);
    header.writeUInt32LE(crc,14);header.writeUInt32LE(bytes.length,18);header.writeUInt32LE(bytes.length,22);header.writeUInt16LE(path.length,26);
    local.push(header,path,bytes);
    const index=Buffer.alloc(46);index.writeUInt32LE(0x02014b50);index.writeUInt16LE(20,4);index.writeUInt16LE(20,6);index.writeUInt16LE(33,14);
    index.writeUInt32LE(crc,16);index.writeUInt32LE(bytes.length,20);index.writeUInt32LE(bytes.length,24);index.writeUInt16LE(path.length,28);index.writeUInt32LE(offset,42);
    central.push(index,path);offset+=header.length+path.length+bytes.length;
  }
  const directory=Buffer.concat(central),end=Buffer.alloc(22);end.writeUInt32LE(0x06054b50);end.writeUInt16LE(files.length,8);end.writeUInt16LE(files.length,10);end.writeUInt32LE(directory.length,12);end.writeUInt32LE(offset,16);
  return Buffer.concat([...local,directory,end]);
}
export async function createNearLimitImageLibrary(url,bearer){
  const source=id(),documentId=id(),headers={Authorization:'Bearer '+bearer};
  async function send(path,options={}){
    const r=await fetch(new URL(path,url),{...options,headers:{...headers,...options.headers}});
    if(!r.ok)throw Error(path+' '+r.status+': '+await r.text());return r;
  }
  await send('/api/v1/documents',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({documentId:source,name:'Near limit seed'})});
  const snapshot=await (await send('/api/v1/documents/'+source+'/document.json')).json();
  snapshot.document.id=documentId;snapshot.document.name='Near-limit image gallery';snapshot.document.assets=[];
  const files=[],sha=bytes=>createHash('sha256').update(bytes).digest('hex');
  for(let i=0;i<250;i++){
    const assetId=id(),bytes=Buffer.from('<svg xmlns="http://www.w3.org/2000/svg" width="64" height="64"><rect width="64" height="64" fill="#087f5b"/><text x="4" y="32">'+i+'</text></svg>');
    snapshot.document.assets.push({id:assetId,contentType:'image/svg+xml',sha256:sha(bytes),byteLength:bytes.length,width:64,height:64,name:'Stress/Group '+Math.floor(i/20)+'/Icon '+String(i).padStart(3,'0')});
    files.push(['assets/'+assetId.replaceAll('-','')+'.svg',bytes]);
  }
  files.unshift(['document.json',Buffer.from(JSON.stringify(snapshot))]);
  const manifest=Buffer.from(JSON.stringify({schemaVersion:1,files:files.map(([path,bytes])=>({path,size:bytes.length,sha256:sha(bytes)}))}));
  const archive=container([['manifest.json',manifest],...files]);
  const imported=await (await send('/api/v1/documents/import/container.figvam',{method:'POST',headers:{'Content-Type':'application/zip'},body:archive})).json();
  if(imported.code!=='ACCEPTED'||!imported.documentId)throw Error('Import rejected: '+JSON.stringify(imported));
  const catalog=await (await send('/api/v1/documents/'+imported.documentId+'/assets')).json();
  if(catalog.assets?.length!==250)throw Error('Near-limit import did not preserve 250 assets');
  return imported.documentId;
}
if(process.argv[1]&&import.meta.url===pathToFileURL(process.argv[1]).href){
  const [url,bearer,photoDirectory]=process.argv.slice(2);
  if(!url||!bearer)throw Error('Usage: node docs/examples/create-image-asset-library.mjs <server-url> <bearer> [product-photo-directory] [--near-limit]');
  console.log(await createImageAssetLibrary(url,bearer,{photoDirectory:photoDirectory==='--near-limit'?undefined:photoDirectory,nearLimit:process.argv.includes('--near-limit')}));
}
