// Mirrors ExternalFontSource; exact versioned Google Fonts CDN WOFF2 URLs only.
const pattern = /^https:\/\/fonts\.gstatic\.com\/s\/[A-Za-z0-9_-]+\/v[0-9]+\/[A-Za-z0-9_-]+\.woff2$/;
export const validExternalFontUrl=(url: unknown): url is string =>
  typeof url === 'string' && url.length <= 1024 && pattern.test(url) && url === url.trim();

export async function readExternalFont(url:string, signal:AbortSignal):Promise<ArrayBuffer> {
  if(!validExternalFontUrl(url))throw new Error('Invalid external font URL');
  const deadline=AbortSignal.any([signal,AbortSignal.timeout(4000)]);
  const response=await fetch(url,{signal:deadline,credentials:'omit',mode:'cors',redirect:'error',referrerPolicy:'no-referrer'});
  const limit=5*1024*1024;
  if(!response.ok||response.headers.get('content-type')?.split(';')[0]?.trim()!=='font/woff2'||
    Number(response.headers.get('content-length'))>limit||!response.body)throw new Error('External font unavailable');
  const reader=response.body.getReader(), chunks:Uint8Array<ArrayBuffer>[]=[];
  let length=0;
  try{
    for(;;){
      const {done,value}=await reader.read();
      if(done)break;
      length+=value.byteLength;
      if(length>limit)throw new Error('External font too large');
      chunks.push(new Uint8Array(value));
    }
  }finally{await reader.cancel().catch(()=>{});}
  if(length===0)throw new Error('Empty external font');
  const bytes=new Uint8Array(length);let offset=0;
  for(const chunk of chunks){bytes.set(chunk,offset);offset+=chunk.length;}
  // Bound WOFF2's declared decoded SFNT size before browser font decoding,
  // as the server does for uploaded fonts. The browser remains the font parser.
  if(length<48)throw new Error('Invalid WOFF2 header');
  const header=new DataView(bytes.buffer);
  if(header.getUint32(0)!==0x774f4632||header.getUint32(8)!==length||
    header.getUint16(12)<1||header.getUint16(12)>256||header.getUint16(14)!==0||
    header.getUint32(16)<12||header.getUint32(16)>32*1024*1024||
    header.getUint32(20)<1||header.getUint32(20)>length-48||
    ![0x00010000,0x4f54544f].includes(header.getUint32(4)))throw new Error('Invalid WOFF2 header');
  return bytes.buffer;
}
