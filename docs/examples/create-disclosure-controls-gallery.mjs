import { randomUUID } from 'node:crypto';
import { pathToFileURL } from 'node:url';
import { setTimeout as delay } from 'node:timers/promises';

const n=value=>({type:'number',value}),t=value=>({type:'string',value}),e=value=>({type:'enum',value}),b=value=>({type:'boolean',value});
const rgba=([red,green,blue,alpha=255])=>({type:'color',red,green,blue,alpha});
const tok=tokenId=>({type:'token',tokenId});
const geom=(x,y,width,height)=>({x:n(x),y:n(y),width:n(width),height:n(height)});

export async function createDisclosureControlsGallery(url,bearer,fetcher=fetch){
  const documentId=randomUUID(),pageId=randomUUID(),screenId=randomUUID();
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
  async function edit(operations){
    const result=await send(base+'/commands/edit-nodes','POST',{
      commandId:randomUUID(),expectedRevision:revision,operations
    });
    revision=result.revision;return result;
  }
  async function readNode(nodeId){
    const response=await send(base+'/nodes/'+nodeId+'?revision='+revision,'GET');
    return response.items?.[0];
  }
  async function readComponent(componentId){
    const response=await send(base+'/components/'+componentId+'?revision='+revision,'GET');
    return response.component;
  }
  await send('/api/v1/documents','POST',{documentId,name:'Disclosure Controls Gallery'});
  await command('add-page',{pageId,name:'Interactive gallery'});
  await command('add-screen',{pageId,screenId,name:'Disclosure Controls Gallery',dimensions:{width:960,height:720}});
  const surface=await token('Surface',[255,255,255],[31,41,55]);
  const background=await token('Background',[244,247,251],[15,23,42]);
  const ink=await token('Ink',[23,34,52],[241,245,249]);
  const border=await token('Border',[210,219,231],[71,85,105]);
  const accent=await token('Accent',[39,86,178],[62,111,205]);
  let form;
  const frame=(parent,name,x,y,w,h,extra={})=>add(parent,'Frame',name,{
    ...geom(x,y,w,h),layout:e('Free'),backgroundColor:tok(surface),borderColor:tok(border),
    borderWidth:n(1),cornerRadius:n(10),...extra
  });
  const label=(parent,name,value,x,y,w,h,extra={})=>add(parent,'Text',name,{
    ...geom(x,y,w,h),text:t(value),textColor:tok(ink),fontSize:n(14),...extra
  });
  await frame(screenId,'Gallery background',0,0,960,720,{backgroundColor:tok(background),cornerRadius:n(0),borderWidth:n(0)});
  // Keep the title above the form; the form itself contains all five control families.
  await label(screenId,'Title','Disclosure Controls Gallery',28,18,904,42,{fontSize:n(30),fontWeight:e('Bold')});
  await label(screenId,'Subtitle','Editable templates · runtime popups · keyboard support · Light and Dark themes',28,64,904,28);
  form=await add(screenId,'Frame','Complex form',{
    ...geom(28,112,904,596),layout:e('Free'),backgroundColor:tok(surface),
    borderColor:tok(border),borderWidth:n(1),cornerRadius:n(12),paddingTop:n(0),paddingRight:n(0),
    paddingBottom:n(0),paddingLeft:n(0)
  });

  const cards={
    select:await frame(form,'Select card',0,0,440,188),
    comboBox:await frame(form,'ComboBox card',464,0,440,188),
    datePicker:await frame(form,'DatePicker card',0,204,440,188),
    timePicker:await frame(form,'TimePicker card',464,204,440,188),
    colorPicker:await frame(form,'ColorPicker card',0,408,904,176)
  };
  const descriptions={
    select:'Single selection · custom template · clearable value',
    comboBox:'Filtered results · allowCustom on/off · no-results state',
    datePicker:'Inclusive date limits · Monday and Sunday week starts',
    timePicker:'Scrollable columns · 12/24-hour labels · minute steps',
    colorPicker:'Saturation / brightness · Hue · Alpha · HEX · custom swatches'
  };
  for(const [key,root] of Object.entries(cards)){
    const title=key==='comboBox'?'ComboBox':key==='datePicker'?'DatePicker':key==='timePicker'?'TimePicker':key==='colorPicker'?'ColorPicker':'Select';
    await label(root,title+' heading',title,16,10,key==='colorPicker'?872:408,24,{fontSize:n(19),fontWeight:e('Bold')});
    await label(root,title+' description',descriptions[key],16,38,key==='colorPicker'?872:408,22,{fontSize:n(12)});
  }

  const props=(x,y,width,height,extra={})=>({...geom(x,y,width,height),widthMode:e('Fixed'),heightMode:e('Fixed'),enabled:b(true),...extra});
  const controls={disabled:{},invalid:{},variants:{}};
  controls.select=await add(cards.select,'Select','Select standard',props(16,78,190,36,{
    value:t('pro'),placeholder:t('Choose a plan'),options:t('basic=Basic\npro=Professional\nenterprise=Enterprise'),allowEmpty:b(true)
  }));
  controls.customSelect=await add(cards.select,'Select','Select custom',props(228,78,190,36,{
    value:t('basic'),placeholder:t('Choose a plan'),options:t('basic=Basic\npro=Professional\nenterprise=Enterprise'),allowEmpty:b(true)
  }));
  controls.comboBox=await add(cards.comboBox,'ComboBox','ComboBox custom values',props(16,78,190,36,{
    value:t('de'),placeholder:t('Search a country'),options:t('es=Spain\nfr=France\nde=Germany\npt=Portugal\nus=United States\nuk=United Kingdom'),allowCustom:b(true)
  }));
  controls.comboBoxNoCustom=await add(cards.comboBox,'ComboBox','ComboBox fixed options',props(228,78,190,36,{
    value:t(''),placeholder:t('Choose a country'),options:t('es=Spain\nfr=France\nde=Germany\npt=Portugal'),allowCustom:b(false)
  }));
  controls.datePicker=await add(cards.datePicker,'DatePicker','DatePicker Monday',props(16,78,190,36,{
    value:t('2026-12-10'),placeholder:t('Choose a date'),minimumDate:t('2026-12-05'),maximumDate:t('2026-12-20'),weekStartsOn:e('Monday')
  }));
  controls.datePickerSunday=await add(cards.datePicker,'DatePicker','DatePicker Sunday',props(228,78,190,36,{
    value:t('2026-12-10'),placeholder:t('Choose a date'),minimumDate:t('2026-12-05'),maximumDate:t('2026-12-20'),weekStartsOn:e('Sunday')
  }));
  controls.timePicker=await add(cards.timePicker,'TimePicker','TimePicker 24-hour',props(16,78,190,36,{
    value:t('18:45'),placeholder:t('Choose a time'),minimumTime:t('08:00'),maximumTime:t('20:00'),minuteStep:n(15),hourCycle:e('24')
  }));
  controls.timePicker12=await add(cards.timePicker,'TimePicker','TimePicker 12-hour',props(228,78,190,36,{
    value:t('14:30'),placeholder:t('Choose a time'),minimumTime:t('08:00'),maximumTime:t('20:00'),minuteStep:n(5),hourCycle:e('12')
  }));
  controls.colorPicker=await add(cards.colorPicker,'ColorPicker','ColorPicker alpha',props(16,78,220,36,{
    value:t('#2F57BFFF'),showAlpha:b(true),swatches:t(Array.from({length:64},(_,i)=>'#'+i.toString(16).padStart(2,'0').toUpperCase()+'1122FF').join('\n'))
  }));
  controls.colorPickerNoAlpha=await add(cards.colorPicker,'ColorPicker','ColorPicker alpha hidden',props(256,78,220,36,{
    value:t('#2F57BF80'),showAlpha:b(false),swatches:t('#2F57BFFF\n#E5A000FF\n#C94D4DFF\n#1F8A70FF')
  }));

  const kinds={select:'Select',comboBox:'ComboBox',datePicker:'DatePicker',timePicker:'TimePicker',colorPicker:'ColorPicker'};
  const variants={
    select:['select','customSelect'],comboBox:['comboBox','comboBoxNoCustom'],
    datePicker:['datePicker','datePickerSunday'],timePicker:['timePicker','timePicker12'],
    colorPicker:['colorPicker','colorPickerNoAlpha']
  };
  const templateIds={};
  const templateOperations=[];
  for(const [family,keys] of Object.entries(variants)){
    for(const key of keys){
      const componentId=randomUUID();templateIds[key]=componentId;
      templateOperations.push({action:'create-default-control-template',nodeId:controls[key],nodeIds:[componentId]});
    }
  }
  await edit(templateOperations);

  const templateConfigurations={};
  for(const [key,componentId] of Object.entries(templateIds)){
    const owner=await readNode(controls[key]);
    if(!owner?.controlTemplate)throw Error('Default template was not assigned to '+key);
    templateConfigurations[key]=owner.controlTemplate;
    if(key==='customSelect'){
      const component=await readComponent(componentId);
      if(!component?.rootNodeId)throw Error('Custom Select component root was not returned.');
      await edit([{
        action:'set',nodeId:component.rootNodeId,
        properties:{
          backgroundColor:tok(accent),cornerRadius:n(16),gap:n(8),
          paddingTop:n(8),paddingRight:n(10),paddingBottom:n(8),paddingLeft:n(10)
        }
      }]);
    }
  }

  // Every family has Disabled and Invalid examples using the same editable template as its standard control.
  for(const [family,kind] of Object.entries(kinds)){
    const root=cards[family];
    const y=family==='colorPicker'?126:126;
    const width=family==='colorPicker'?220:190;
    const xDisabled=16,xInvalid=family==='colorPicker'?256:228;
    controls.disabled[family]=await add(root,kind,kind+' disabled',props(xDisabled,y,width,32,{
      enabled:b(false),value:family==='select'?t('pro'):family==='comboBox'?t('de'):family==='datePicker'?t('2026-12-10'):family==='timePicker'?t('14:30'):t('#2F57BFFF'),
      ...(family==='select'?{options:t('basic=Basic\npro=Professional\nenterprise=Enterprise'),placeholder:t('Choose a plan'),allowEmpty:b(true)}:{}),
      ...(family==='comboBox'?{options:t('es=Spain\nde=Germany'),placeholder:t('Search'),allowCustom:b(true)}:{}),
      ...(family==='datePicker'?{minimumDate:t('2026-12-05'),maximumDate:t('2026-12-20'),weekStartsOn:e('Monday')}:{}),
      ...(family==='timePicker'?{minimumTime:t('08:00'),maximumTime:t('20:00'),minuteStep:n(15),hourCycle:e('24')}:{})
    }));
    controls.invalid[family]=await add(root,kind,kind+' invalid',props(xInvalid,y,width,32,{
      invalid:b(true),value:family==='select'?t('pro'):family==='comboBox'?t('de'):family==='datePicker'?t('2026-12-10'):family==='timePicker'?t('14:30'):t('#2F57BFFF'),
      ...(family==='select'?{options:t('basic=Basic\npro=Professional\nenterprise=Enterprise'),placeholder:t('Choose a plan'),allowEmpty:b(true)}:{}),
      ...(family==='comboBox'?{options:t('es=Spain\nde=Germany'),placeholder:t('Search'),allowCustom:b(true)}:{}),
      ...(family==='datePicker'?{minimumDate:t('2026-12-05'),maximumDate:t('2026-12-20'),weekStartsOn:e('Monday')}:{}),
      ...(family==='timePicker'?{minimumTime:t('08:00'),maximumTime:t('20:00'),minuteStep:n(15),hourCycle:e('24')}:{})
    }));
  }
  const assignmentOperations=[];
  for(const family of Object.keys(kinds)){
    const sourceKey=family==='select'?'select':family==='comboBox'?'comboBox':family==='datePicker'?'datePicker':family==='timePicker'?'timePicker':'colorPicker';
    for(const state of ['disabled','invalid']){
      assignmentOperations.push({
        action:'set-control-template',nodeId:controls[state][family],
        controlTemplate:templateConfigurations[sourceKey]
      });
    }
  }
  await edit(assignmentOperations);
  return {documentId,revision,screenId,formId:form,controls,templateIds};
}
if(process.argv[1]&&import.meta.url===pathToFileURL(process.argv[1]).href){
  const url=process.env.FIGVAM_URL,bearer=process.env.FIGVAM_TOKEN;
  if(!url||!bearer)throw Error('Set FIGVAM_URL and FIGVAM_TOKEN.');
  console.log(JSON.stringify(await createDisclosureControlsGallery(url,bearer),null,2));
}
