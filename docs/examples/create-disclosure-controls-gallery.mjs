import { randomUUID } from 'node:crypto';
import { pathToFileURL } from 'node:url';
import { setTimeout as delay } from 'node:timers/promises';

const n=value=>({type:'number',value}),t=value=>({type:'string',value}),e=value=>({type:'enum',value});
const rgba=([red,green,blue,alpha=255])=>({type:'color',red,green,blue,alpha});
const tok=tokenId=>({type:'token',tokenId});
const geom=(x,y,width,height)=>({x:n(x),y:n(y),width:n(width),height:n(height)});

export async function createDisclosureControlsGallery(url,bearer,fetcher=fetch){
  const documentId=randomUUID(),pageId=randomUUID();
  const base='/api/v1/documents/'+documentId,headers={Authorization:'Bearer '+bearer,'Content-Type':'application/json'};
  let revision=0;
  async function send(path,method,data){
    for(let i=0;;i++){
      const response=await fetcher(new URL(path,url),{method,headers,body:JSON.stringify(data)});
      if(response.status===429&&i<2){await response.text();await delay((Number(response.headers.get('retry-after'))||60)*1000);continue;}
      if(!response.ok)throw Error(method+' '+path+' '+response.status+': '+await response.text());
      return response.json();
    }
  }
  async function command(name,data){
    const result=await send(base+'/commands/'+name,'POST',{commandId:randomUUID(),...data});
    revision=result.revision;return result;
  }
  async function add(parentId,kind,name,properties){
    const nodeId=randomUUID();await command('add-node',{nodeId,parentId,kind,name,properties});return nodeId;
  }
  async function token(name,light,dark){
    const tokenId=randomUUID();
    await command('add-token',{tokenId,name:'Disclosure Gallery/'+name,type:0,
      values:{Light:{expression:'literal',value:rgba(light)},Dark:{expression:'literal',value:rgba(dark)}}});
    return tokenId;
  }
  await send('/api/v1/documents','POST',{documentId,name:'Disclosure Controls Gallery'});
  await command('add-page',{pageId,name:'Interactive gallery'});
  const screenId=randomUUID();
  await command('add-screen',{pageId,screenId,name:'Disclosure Controls Gallery',dimensions:{width:960,height:720}});
  const surface=await token('Surface',[255,255,255],[31,41,55]);
  const background=await token('Background',[244,247,251],[15,23,42]);
  const ink=await token('Ink',[23,34,52],[241,245,249]);
  const border=await token('Border',[210,219,231],[71,85,105]);
  const accent=await token('Accent',[39,86,178],[62,111,205]);
  const frame=(parent,name,x,y,w,h,extra={})=>add(parent,'Frame',name,{
    ...geom(x,y,w,h),layout:e('Free'),backgroundColor:tok(surface),borderColor:tok(border),
    borderWidth:n(1),cornerRadius:n(10),...extra
  });
  const label=(parent,name,value,x,y,w,h,extra={})=>add(parent,'Text',name,{
    ...geom(x,y,w,h),text:t(value),textColor:tok(ink),fontSize:n(14),...extra
  });
  await frame(screenId,'Gallery background',0,0,960,720,{backgroundColor:tok(background),cornerRadius:n(0),borderWidth:n(0)});
  await label(screenId,'Title','Disclosure Controls Gallery',28,18,904,42,{fontSize:n(30),fontWeight:e('Bold')});
  await label(screenId,'Subtitle','Select · ComboBox · DatePicker · TimePicker · ColorPicker. Open Preview and interact with each control.',28,64,904,28);

  const cards=[
    {key:'select',title:'Select',description:'Single selection, clearable value and anchored options.',x:28,y:112,w:440,h:170},
    {key:'comboBox',title:'ComboBox',description:'Searchable options with optional custom values.',x:492,y:112,w:440,h:170},
    {key:'datePicker',title:'DatePicker',description:'Six-week calendar, date limits and Monday-first week.',x:28,y:300,w:440,h:170},
    {key:'timePicker',title:'TimePicker',description:'Independent hour and minute columns with a 15-minute step.',x:492,y:300,w:440,h:170},
    {key:'colorPicker',title:'ColorPicker',description:'Saturation / brightness field, hue, alpha, HEX and reusable swatches.',x:28,y:488,w:904,h:190}
  ];
  const controls={};
  for(const card of cards){
    const root=await frame(screenId,card.title+' card',card.x,card.y,card.w,card.h);
    await label(root,card.title+' heading',card.title,16,12,card.w-32,26,{fontSize:n(19),fontWeight:e('Bold')});
    await label(root,card.title+' description',card.description,16,42,card.w-32,26,{fontSize:n(12)});
    const width=card.key==='colorPicker'?360:300;
    const height=36;
    const x=16,y=card.key==='colorPicker'?96:92;
    const props={...geom(x,y,width,height),widthMode:e('Fixed'),heightMode:e('Fixed'),enabled:{type:'boolean',value:true}};
    switch(card.key){
      case 'select':
        Object.assign(props,{value:t('pro'),placeholder:t('Choose a plan'),options:t('basic=Basic\\npro=Professional\\nenterprise=Enterprise'),allowEmpty:{type:'boolean',value:true}});
        break;
      case 'comboBox':
        Object.assign(props,{value:t(''),placeholder:t('Search a country'),options:t('es=Spain\\nfr=France\\nde=Germany\\npt=Portugal\\nus=United States\\nuk=United Kingdom'),allowCustom:{type:'boolean',value:true}});
        break;
      case 'datePicker':
        Object.assign(props,{value:t('2026-12-10'),placeholder:t('Choose a date'),minimumDate:t('2026-01-01'),maximumDate:t('2027-12-31'),weekStartsOn:e('Monday')});
        break;
      case 'timePicker':
        Object.assign(props,{value:t('14:30'),placeholder:t('Choose a time'),minimumTime:t('08:00'),maximumTime:t('20:00'),minuteStep:n(15),hourCycle:e('24')});
        break;
      case 'colorPicker':
        Object.assign(props,{value:t('#2F57BFFF'),showAlpha:{type:'boolean',value:true},swatches:t('#2F57BFFF\\n#E5A000FF\\n#C94D4DFF\\n#1F8A70FF\\n#845EC2FF\\n#2D6CDF80')});
        break;
    }
    controls[card.key]=await add(root,card.key==='comboBox'?'ComboBox':card.key==='datePicker'?'DatePicker':card.key==='timePicker'?'TimePicker':card.key==='colorPicker'?'ColorPicker':'Select',card.title,props);
  }
  const operations=Object.values(controls).map(nodeId=>({
    action:'create-default-control-template',nodeId,nodeIds:[randomUUID()]
  }));
  const result=await send(base+'/commands/edit-nodes','POST',{
    commandId:randomUUID(),expectedRevision:revision,operations
  });
  revision=result.revision;
  return {documentId,revision,screenId,controls};
}
if(process.argv[1]&&import.meta.url===pathToFileURL(process.argv[1]).href){
  const url=process.env.FIGVAM_URL,bearer=process.env.FIGVAM_TOKEN;
  if(!url||!bearer)throw Error('Set FIGVAM_URL and FIGVAM_TOKEN.');
  console.log(JSON.stringify(await createDisclosureControlsGallery(url,bearer),null,2));
}
