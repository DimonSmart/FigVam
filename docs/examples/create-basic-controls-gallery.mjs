import { randomUUID } from 'node:crypto';
import { pathToFileURL } from 'node:url';
import { setTimeout as delay } from 'node:timers/promises';

const n=value=>({type:'number',value}),t=value=>({type:'string',value}),e=value=>({type:'enum',value}),b=value=>({type:'boolean',value});
const token=tokenId=>({type:'token',tokenId}),ct=tokenId=>({valueType:'token',tokenId});
const geom=(x,y,width,height)=>({x:n(x),y:n(y),width:n(width),height:n(height)});
const rgba=([red,green,blue,alpha=255])=>({type:'color',red,green,blue,alpha});
const number=value=>({valueType:'number',value}),bool=value=>({valueType:'bool',value}),str=value=>({valueType:'text',value});
const kinds=['Checkbox','RadioButton','Switch','TextInput','Slider','ProgressBar'];

export async function createBasicControlsGallery(url,bearer,fetcher=fetch){
  const documentId=randomUUID(),pageId=randomUUID(),libraryPage=randomUUID(),libraryScreen=randomUUID();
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
    await command('add-token',{tokenId,name:'Basic Controls/'+name,type:0,values:{Light:{expression:'literal',value:rgba(light)},Dark:{expression:'literal',value:rgba(dark)}}});return tokenId;
  }
  const edit=operations=>command('edit-nodes',{expectedRevision:revision,operations});
  await send('/api/v1/documents','POST',{documentId,name:'Universal Control Templates — Basic Controls Gallery'});
  await command('add-page',{pageId,name:'Basic Controls'});
  await command('add-page',{pageId:libraryPage,name:'Template sources'});
  await command('add-screen',{pageId:libraryPage,screenId:libraryScreen,name:'Ordinary component definitions',dimensions:{width:1000,height:1800}});
  const ink=await color('Ink',[28,43,60],[230,237,248]);
  const surface=await color('Surface',[248,250,253],[21,28,40]);
  const field=await color('Field',[255,255,255],[35,47,63]);
  const accent=await color('Accent',[45,92,181],[94,145,233]);
  const outline=await color('Outline',[125,145,169],[106,126,150]);
  const muted=await color('Muted',[218,227,239],[53,69,91]);
  const hover=await color('Hover',[230,240,255],[42,61,88]);
  const danger=await color('Invalid',[185,35,55],[255,118,136]);
  const white=await color('Mark',[255,255,255],[255,255,255]);
  const label=(parent,name,value,x,y,width,height,extra={})=>add(parent,'Text',name,{...geom(x,y,width,height),text:t(value),textColor:token(ink),fontSize:n(15),...extra});
  const box=(parent,name,x,y,width,height,color,radius=0,extra={})=>add(parent,'Frame',name,{...geom(x,y,width,height),layout:e('Free'),backgroundColor:token(color),cornerRadius:n(radius),...extra});
  const ellipse=(parent,name,x,y,width,height,color)=>add(parent,'Ellipse',name,{...geom(x,y,width,height),backgroundColor:token(color)});
  const screens={},templates={},instances={};
  async function screen(name){
    const screenId=randomUUID();
    await command('add-screen',{pageId,screenId,name,dimensions:{width:1000,height:680}});
    await box(screenId,'Canvas',0,0,1000,680,surface);
    await label(screenId,'Heading',name,32,20,920,42,{fontSize:n(28),fontWeight:e('Bold')});
    return screenId;
  }
  async function template(kind,style,index){
    const second=style!==0,third=style===2,vertical=kind==='Slider'&&second;
    const w=vertical?100:kind==='Switch'?240:kind==='TextInput'?320:280;
    const h=vertical?160:kind==='TextInput'?76:kind==='ProgressBar'?54:kind==='Slider'?60:second?52:40;
    const root=await add(libraryScreen,'Frame',kind+(third?' / segmented':second?' / alternate':' / compact'),{...geom(20+style*320,20+index*280,w,h),layout:e('Free')});
    const roles={},bindings=[],variants=[],geometryBindings=[],textBindings=[],slots=[];
    let omitEmptyLabel=false;
    const bind=(nodeId,property,name,type,defaultValue,context,tokenType)=>bindings.push({nodeId,property,name,type,defaultValue,context,tokenType});
    if(['Checkbox','RadioButton','Switch'].includes(kind)){
      roles[root]='ClickSurface';
      const radio=kind==='RadioButton',sw=kind==='Switch';
      const cy=Math.floor(h/2),diameter=third?16:second?28:20;
      const frame=await box(root,sw?'Track':'Indicator',12,cy-diameter/2,sw?54:diameter,diameter,muted,sw?diameter/2:radio?diameter/2:second?8:3,{borderColor:token(outline),borderWidth:n(1)});
      roles[frame]=sw?'Track':'Indicator';
      if(third&&radio){
        // Segment the entire click surface, not only its selection marker.
        bind(root,'cornerRadius','Segment radius',3,number(18));
        bind(root,'borderColor','Segment outline',4,ct(outline),null,0);
        bind(root,'borderWidth','Segment border',3,number(1));
        variants.push([8,3,'Selected',{'Segment outline':ct(accent),'Segment border':number(3)}]);
      }
      if(sw){
        const thumb=await ellipse(root,'Thumb',15,cy-diameter/2+3,diameter-6,diameter-6,white);roles[thumb]='Thumb';
        bind(thumb,'x','Thumb position',3,number(15));
        bind(frame,'backgroundColor','Track fill',4,ct(muted),null,0);
        variants.push([8,3,'On',{'Thumb position':number(12+54-diameter+3),'Track fill':ct(accent)}]);
      }else{
        const mark=radio?await ellipse(root,'Selection mark',17,cy-diameter/2+5,diameter-10,diameter-10,accent):
          await label(root,'Check mark','✓',12,cy-diameter/2-1,diameter,diameter+3,{textColor:token(accent),fontSize:n(diameter),fontWeight:e('Bold'),textAlignment:e('Center')});
        roles[mark]=radio?'SelectionMark':'CheckMark';
        bind(mark,'visible','Checked',2,bool(false),'Checked');
        if(!radio){
          const mixed=await box(root,'Indeterminate mark',17,cy-2,diameter-10,4,accent,2);roles[mixed]='IndeterminateMark';
          bind(mixed,'visible','Indeterminate',2,bool(false),'Indeterminate');
        }
      }
      const text=await label(root,'Label','Option',sw?76:diameter+24,cy-10,w-(sw?84:diameter+32),24,{fontSize:n(second?17:14)});roles[text]='Label';
      bind(text,'text','Text',0,str('Option'),'Text');omitEmptyLabel=true;
      bind(root,'opacity','Opacity',3,number(1));variants.push([16,2,'Disabled',{'Opacity':number(.45)}]);
      bind(root,'backgroundColor','Surface',4,ct(second?field:surface),null,0);
      variants.push([1,1,'Hover',{'Surface':ct(hover)}],[4,4,'Focused',{'Surface':ct(hover)}],[32,4,'Invalid',{'Surface':ct(hover)}]);
    }else if(kind==='TextInput'){
      roles[root]='FieldContainer';
      const title=await label(root,'Floating label','Field',12,5,w-24,20,{fontSize:n(second?15:13)});roles[title]='Label';
      const prefix=await add(root,'Frame','Prefix slot',{...geom(0,24,32,40),layout:e('Free')});slots.push(['Prefix',prefix]);
      const editor=await add(root,'TextInput','Native editor',{...geom(32,24,w-100,40),fontSize:n(15),backgroundColor:token(field),textColor:token(ink),borderColor:token(outline),borderWidth:n(1),cornerRadius:n(second?18:4)});roles[editor]='InputEditor';
      const suffix=await add(root,'Frame','Suffix slot',{...geom(w-68,24,28,40),layout:e('Free')});slots.push(['Suffix',suffix]);
      const clear=await box(root,'Clear button',w-38,28,30,30,muted,15);roles[clear]='ClearButton';
      await label(clear,'Clear glyph','×',0,3,30,24,{textAlignment:e('Center'),fontSize:n(19)});
      bind(editor,'borderColor','Border',4,ct(outline),null,0);
      bind(title,'fontSize','Label size',3,number(second?15:13));
      bind(title,'y','Label position',3,number(5));
      variants.push([4,4,'Focused',{'Border':ct(accent),'Label size':number(12),'Label position':number(0)}],
        [128,4,'Has value',{'Label size':number(12),'Label position':number(0)}],
        [132,4,'Focused with value',{'Border':ct(accent),'Label size':number(12),'Label position':number(0)}],
        [32,4,'Invalid',{'Border':ct(danger)}]);
      bind(root,'opacity','Opacity',3,number(1));variants.push([16,2,'Disabled',{'Opacity':number(.45)}]);
    }else{
      const slider=kind==='Slider',tx=vertical?40:12,ty=vertical?12:18,tw=vertical?10:w-24,th=vertical?h-44:second?18:8;
      if(slider)roles[root]='SliderSurface';
      const track=await box(root,'Track',tx,ty,tw,th,muted,Math.min(tw,th)/2);roles[track]='Track';
      const fill=await box(root,slider?'Filled track':'Indicator',tx,ty,tw,th,accent,Math.min(tw,th)/2);roles[fill]=slider?'FilledTrack':'Indicator';
      const axis=vertical?1:0;
      geometryBindings.push({contextField:'NormalizedValue',targetNodeId:fill,referenceNodeId:track,operation:1,axis});
      if(slider){
        const size=20,thumb=await ellipse(root,'Thumb',vertical?tx+(tw-size)/2:tx,vertical?ty:ty+(th-size)/2,size,size,accent);
        roles[thumb]='Thumb';geometryBindings.push({contextField:'NormalizedValue',targetNodeId:thumb,referenceNodeId:track,operation:0,axis});
        bind(root,'opacity','Opacity',3,number(1));variants.push([16,2,'Disabled',{'Opacity':number(.45)}]);
      }else{
        bind(fill,'backgroundColor','Indicator color',4,ct(accent),null,0);
        variants.push([64,4,'Indeterminate',{'Indicator color':ct(outline)}],[32,4,'Invalid',{'Indicator color':ct(danger)}]);
      }
      const value=await label(root,'Value label','0%',12,vertical?h-27:32,w-24,22,{fontSize:n(13),textAlignment:e('Center')});
      roles[value]='ValueLabel';textBindings.push({contextField:'NormalizedValue',targetNodeId:value,format:1});
    }
    const definitionId=randomUUID();
    await command('add-component-definition',{componentId:definitionId,rootNodeId:root,name:kind+(third?' Segmented':second?' Alternate':' Compact'),description:'Editable ordinary component'});
    const contextBindings={},parameterIds={};
    for(const {nodeId,property,name,type,defaultValue,context,tokenType} of bindings){
      const parameterId=randomUUID();parameterIds[name]=parameterId;
      await command('add-component-parameter',{definitionId,parameterId,name,type,defaultValue,nodeId,property,...(tokenType===undefined?{}:{tokenType})});
      if(context)contextBindings[parameterId]=context;
    }
    for(const [name,containerNodeId] of slots)await command('add-component-slot',{definitionId,slotId:randomUUID(),containerNodeId,name});
    const stateVariants=[];
    for(const [state,kind,name,changes] of variants){
      const variantId=randomUUID();
      await command('add-component-variant',{definitionId,variantId,name,kind,baseVariantId:null,parameterChanges:Object.fromEntries(Object.entries(changes).map(([name,value])=>[parameterIds[name],value]))});
      stateVariants.push({state,variantId});
    }
    await edit([{action:'set-control-template-roles',nodeId:definitionId,controlTemplateRoles:{controlKind:kind,roles,geometryBindings,textBindings,omitEmptyLabel}}]);
    return {w,h,config:{full:{assignment:{definitionId,contextBindings,stateVariants},parameterOverrides:{}},partTemplates:{}},definitionId};
  }
  async function instance(screenId,kind,style,name,x,y,props={}){
    const {w,h,config}=templates[kind][style];
    const nodeId=await add(screenId,kind,name,{...geom(x,y,w,h),...props});
    await edit([{action:'set-control-template',nodeId,controlTemplate:config}]);return nodeId;
  }
  for(const [index,kind] of kinds.entries()){
    templates[kind]=[await template(kind,0,index),await template(kind,1,index)];
    if(kind==='RadioButton'||kind==='Switch')templates[kind].push(await template(kind,2,index));
    const id=screens[kind]=await screen(kind+' Gallery');instances[kind]=[];
    for(const style of templates[kind].keys()){
      const x=32+style*(templates[kind].length===3?320:480);
      await label(id,'Style title',style===2?(kind==='RadioButton'?'Segmented':'Compact track'):style?'Alternate / large':'Compact',x,78,templates[kind].length===3?300:420,30,{fontSize:n(19),fontWeight:e('Bold')});
      for(let state=0;state<3;state++){
        const props=kind==='Checkbox'?{text:t(state===2?'Mixed':'Option '+(state+1)),allowIndeterminate:b(true),checked:b(state===1),indeterminate:b(state===2)}:
          kind==='RadioButton'?{text:t('Choice '+(state+1)),group:t('gallery-'+style),checked:b(state===0)}:
          kind==='Switch'?{text:t(state===2?'':'Notifications'),checked:b(state===1)}:
          kind==='TextInput'?{placeholder:t('Enter value'),value:t(state===1?'Example':''),...(state===2?{inputType:e('Password')}:{})}:
          kind==='Slider'?{minimum:n(0),maximum:n(100),step:n(5),value:n(state*50),orientation:e(style?'Vertical':'Horizontal')}:
          {minimum:n(0),maximum:n(100),value:n(state*50),indeterminate:b(state===2)};
        const posY=kind==='Slider'&&style?120+state*178:120+state*108;
        instances[kind].push(await instance(id,kind,style,kind+' '+style+' '+state,x,posY,props));
      }
      if(kind==='TextInput'){
        const multi=await instance(id,kind,style,'Multiline',x,444,{multiline:b(true),value:t('First line\nSecond line')});
        instances[kind].push(multi);
        if(style===0)await label(multi,'Suffix','*',0,6,24,24,{controlSlot:t('Suffix')});
      }
      if(kind!=='ProgressBar'&&!(kind==='Slider'&&style)){
        const disabled=kind==='Slider'?{value:n(25),enabled:b(false)}:
          kind==='TextInput'?{value:t('Read only'),enabled:b(false)}:{text:t('Disabled'),enabled:b(false)};
        instances[kind].push(await instance(id,kind,style,'Disabled',x,kind==='TextInput'?550:462,disabled));
      }
    }
  }
  const form=screens.form=await screen('Form Showcase');
  const controls={};
  controls.text=await instance(form,'TextInput',0,'Email',32,80,{placeholder:t('Email address')});
  controls.password=await instance(form,'TextInput',1,'Password',32,175,{placeholder:t('Password'),inputType:e('Password')});
  await label(controls.text,'Prefix','@',0,6,28,24,{controlSlot:t('Prefix'),textAlignment:e('Center')});
  controls.checkbox=await instance(form,'Checkbox',0,'Terms',32,270,{text:t('Accept terms')});
  controls.radioA=await instance(form,'RadioButton',0,'Personal',32,322,{text:t('Personal'),group:t('form-plan'),checked:b(true)});
  controls.radioB=await instance(form,'RadioButton',1,'Business',32,375,{text:t('Business'),group:t('form-plan')});
  controls.switch=await instance(form,'Switch',1,'Notifications',520,80,{text:t('Notifications')});
  controls.slider=await instance(form,'Slider',0,'Volume',520,170,{minimum:n(0),maximum:n(100),step:n(5),value:n(25)});
  controls.progress=await instance(form,'ProgressBar',0,'Completion',520,265,{value:n(25)});
  controls.advance=await add(form,'Button','Advance progress',{...geom(520,345,220,44),text:t('Advance progress')});
  await command('create-scenario',{scenario:{id:randomUUID(),screenId:form,nodeId:controls.advance,event:0,actions:[{type:'setDemoValue',nodeId:controls.progress,value:'75'}]}});
  return {documentId,revision,screens,instances,controls,definitions:Object.fromEntries(kinds.map(kind=>[kind,templates[kind].map(t=>t.definitionId)]))};
}
if(process.argv[1]&&import.meta.url===pathToFileURL(process.argv[1]).href){
  const url=process.env.FIGVAM_URL,bearer=process.env.FIGVAM_TOKEN;
  if(!url||!bearer)throw Error('Set FIGVAM_URL and FIGVAM_TOKEN.');
  console.log(JSON.stringify(await createBasicControlsGallery(url,bearer),null,2));
}
