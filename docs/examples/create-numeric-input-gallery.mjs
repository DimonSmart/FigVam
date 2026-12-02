import { randomUUID } from 'node:crypto';
import { pathToFileURL } from 'node:url';
import { setTimeout as delay } from 'node:timers/promises';

const n=value=>({type:'number',value}),t=value=>({type:'string',value}),e=value=>({type:'enum',value}),b=value=>({type:'boolean',value});
const token=tokenId=>({type:'token',tokenId}),ct=tokenId=>({valueType:'token',tokenId});
const geom=(x,y,width,height)=>({x:n(x),y:n(y),width:n(width),height:n(height)});
const rgba=([red,green,blue,alpha=255])=>({type:'color',red,green,blue,alpha});
const pad=value=>Object.fromEntries(['Top','Right','Bottom','Left'].map(side=>['padding'+side,n(value)]));

export async function createNumericInputGallery(url,bearer,fetcher=fetch){
  const documentId=randomUUID(),pageId=randomUUID(),screenId=randomUUID(),libraryPage=randomUUID(),libraryScreen=randomUUID();
  const base='/api/v1/documents/'+documentId,headers={Authorization:'Bearer '+bearer,'Content-Type':'application/json'};
  let revision=0;
  async function send(path,method,data){
    for(let i=0;;i++){
      const response=await fetcher(new URL(path,url),{method,headers,...(data===undefined?{}:{body:JSON.stringify(data)})});
      if(response.status===429&&i<2){await response.text();await delay((Number(response.headers.get('retry-after'))||60)*1000);continue;}
      if(!response.ok)throw Error(method+' '+path+' '+response.status+': '+await response.text());
      return response.json();
    }
  }
  async function command(name,data){
    const result=await send(base+'/commands/'+name,'POST',{commandId:randomUUID(),...data});revision=result.revision;return result;
  }
  async function add(parentId,kind,name,properties){
    const nodeId=randomUUID();await command('add-node',{nodeId,parentId,kind,name,properties});return nodeId;
  }
  async function color(name,light,dark){
    const tokenId=randomUUID();
    await command('add-token',{tokenId,name:'Numeric Gallery/'+name,type:0,values:{Light:{expression:'literal',value:rgba(light)},Dark:{expression:'literal',value:rgba(dark)}}});return tokenId;
  }
  await send('/api/v1/documents','POST',{documentId,name:'NumericInput Template Gallery'});
  await command('add-page',{pageId,name:'Gallery'});
  await command('add-screen',{pageId,screenId,name:'NumericInput Template Gallery',dimensions:{width:1000,height:840}});
  await command('add-page',{pageId:libraryPage,name:'Template sources'});
  await command('add-screen',{pageId:libraryPage,screenId:libraryScreen,name:'Ordinary components',dimensions:{width:1000,height:1050}});
  const ink=await color('Ink',[28,43,60],[230,237,248]);
  const surface=await color('Surface',[248,250,253],[21,28,40]);
  const fieldColor=await color('Field',[255,255,255],[35,47,63]);
  const accent=await color('Accent',[45,92,181],[94,145,233]);
  const normal=await color('Button',[218,232,251],[46,69,104]);
  const hover=await color('Hover',[182,210,250],[58,92,146]);
  const pressed=await color('Pressed',[156,188,234],[79,111,160]);
  const disabled=await color('Disabled',[231,235,240],[46,52,61]);
  const danger=await color('Invalid',[185,35,55],[255,118,136]);
  const border=await color('Outline',[125,145,169],[106,126,150]);
  await add(screenId,'Frame','Background',{...geom(0,0,1000,840),backgroundColor:token(surface)});
  await add(screenId,'Text','Heading',{...geom(32,20,920,48),fontSize:n(30),text:t('NumericInput Template Gallery'),fontWeight:e('Bold'),textColor:token(ink)});
  const examples=[
    {name:'Classic Desktop',width:200,height:44,mode:'classic'},
    {name:'Rounded Buttons',width:244,height:48,mode:'rounded'},
    {name:'Mobile Stepper',width:270,height:54,mode:'mobile'},
    {name:'Vertical Stepper',width:116,height:132,mode:'vertical'},
    {name:'Input Only',width:200,height:48,mode:'input'},
    {name:'Custom Capsule',width:285,height:78,mode:'custom'}
  ];
  const controls=[];
  for(const [index,spec] of examples.entries()){
    const {name,width,height,mode}=spec;
    const root=await add(libraryScreen,'Frame',name,{...geom(28+(index%2)*480,22+Math.floor(index/2)*310,width,height),
      layout:e(mode==='vertical'?'Vertical':'Horizontal'),gap:n(mode==='classic'?2:8),crossAlignment:e('Center'),
      ...(mode==='custom'?{backgroundColor:token(accent),cornerRadius:n(39),...pad(8)}:{})});
    const roles={},styleTargets=[];
    async function button(parent,role,round=false,vertical=false){
      const size=mode==='custom'?48:mode==='classic'?28:36;
      const shape=await add(parent,'Frame',role,{width:n(size),height:n(vertical?30:size),
        ...(mode==='classic'?{widthMode:e('Fill'),heightMode:e('Fill')}:{}),
        layout:e('Horizontal'),mainAlignment:e('Center'),crossAlignment:e('Center'),backgroundColor:token(normal),
        cornerRadius:n(round?size/2:5)});
      await add(shape,'Text',role+' symbol',{text:t(role==='Increment'?'+':'−'),fontSize:n(18),fontWeight:e('Bold'),
        widthMode:e('Content'),heightMode:e('Content'),wrap:b(false),textColor:token(ink)});
      roles[shape]=role;styleTargets.push({nodeId:shape,property:'backgroundColor',base:normal,hover,pressed,focused:accent,disabled,invalid:normal});
    }
    if(['mobile','custom'].includes(mode))await button(root,'Decrement',mode==='custom');
    if(mode==='vertical')await button(root,'Increment',false,true);
    const editor=await add(root,'TextInput','Number field',{widthMode:e('Fill'),heightMode:e('Fill'),fontSize:n(mode==='custom'?24:16),
      backgroundColor:token(fieldColor),textColor:token(ink),borderColor:token(border),borderWidth:n(1),cornerRadius:n(mode==='custom'?27:6),
      ...pad(6)});
    roles[editor]='ValueEditor';styleTargets.push({nodeId:editor,property:'borderColor',base:border,hover:accent,pressed:accent,focused:accent,disabled,invalid:danger});
    if(mode==='classic'){
      const column=await add(root,'Frame','Spin buttons',{layout:e('Vertical'),width:n(28),heightMode:e('Fill'),gap:n(2)});
      await button(column,'Increment',false,true);await button(column,'Decrement',false,true);
    }
    if(mode==='rounded'){await button(root,'Increment',true);await button(root,'Decrement',true);}
    if(['mobile','custom'].includes(mode))await button(root,'Increment',mode==='custom');
    if(mode==='vertical')await button(root,'Decrement',false,true);
    const definitionId=randomUUID();
    await command('add-component-definition',{componentId:definitionId,rootNodeId:root,name,description:'Ordinary editable component with functional roles'});
    const styleParams=[];
    for(const target of styleTargets){
      const parameterId=randomUUID();await command('add-component-parameter',{definitionId,parameterId,name:target.property+' '+styleParams.length,
        type:4,tokenType:0,defaultValue:ct(target.base),nodeId:target.nodeId,property:target.property});
      styleParams.push({...target,parameterId});
    }
    const placeholder=randomUUID();
    await command('add-component-parameter',{definitionId,parameterId:placeholder,name:'Placeholder',type:0,defaultValue:{valueType:'text',value:''},nodeId:editor,property:'placeholder'});
    const stateVariants=[];
    for(const [label,kind,state,key] of [['Default',0,0,'base'],['Hover',1,1,'hover'],['Pressed',4,2,'pressed'],['Focused',4,4,'focused'],['Disabled',2,16,'disabled'],['Invalid',4,32,'invalid']]){
      const variantId=randomUUID();
      await command('add-component-variant',{definitionId,variantId,name:label,kind,baseVariantId:null,
        parameterChanges:Object.fromEntries(styleParams.map(p=>[p.parameterId,ct(p[key])]))});
      stateVariants.push({state,variantId});
    }
    await command('edit-nodes',{expectedRevision:revision,operations:[{action:'set-control-template-roles',nodeId:definitionId,controlTemplateRoles:{controlKind:'NumericInput',roles}}]});
    const config={full:{assignment:{definitionId,contextBindings:{[placeholder]:'Placeholder'},stateVariants},parameterOverrides:{}},partTemplates:{}};
    const x=32+(index%2)*480,y=92+Math.floor(index/2)*240;
    await add(screenId,'Text',name+' heading',{...geom(x,y,440,34),text:t(name),fontSize:n(20),fontWeight:e('Bold'),textColor:token(ink)});
    const controlId=await add(screenId,'NumericInput',name,{...geom(x,y+42,width,height),minimum:n(0),maximum:n(10),step:n(1),value:n(index===0?0:index===1?10:4),placeholder:t('Enter number')});
    const disabledId=await add(screenId,'NumericInput',name+' disabled',{...geom(x+300,y+42,Math.min(width,145),height),minimum:n(0),maximum:n(10),value:n(5),enabled:b(false)});
    // The disabled sample uses the same component, not a separate design.
    await command('edit-nodes',{expectedRevision:revision,operations:[{action:'set-control-template',nodeId:controlId,controlTemplate:config},{action:'set-control-template',nodeId:disabledId,controlTemplate:config}]});
    controls.push({name,controlId,disabledId,definitionId,roles:Object.values(roles)});
  }
  return {documentId,screenId,revision,controls};
}
if(process.argv[1]&&import.meta.url===pathToFileURL(process.argv[1]).href){
  const url=process.env.FIGVAM_URL,bearer=process.env.FIGVAM_TOKEN;
  if(!url||!bearer)throw Error('Set FIGVAM_URL and FIGVAM_TOKEN.');
  console.log(JSON.stringify(await createNumericInputGallery(url,bearer),null,2));
}
