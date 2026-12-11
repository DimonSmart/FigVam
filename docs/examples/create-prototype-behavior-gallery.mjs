import {randomUUID} from 'node:crypto';
import {pathToFileURL} from 'node:url';
import {setTimeout as delay} from 'node:timers/promises';

const n=value=>({type:'number',value}),t=value=>({type:'string',value}),b=value=>({type:'boolean',value}),e=value=>({type:'enum',value});
const geom=(x,y,width,height)=>({x:n(x),y:n(y),width:n(width),height:n(height)});
const color=(red,green,blue)=>({type:'color',red,green,blue,alpha:255});
const scalar=value=>typeof value==='boolean'?{type:0,boolean:value}:typeof value==='number'?{type:2,number:value}:{type:1,string:value};
const literal=value=>({type:'literal',value:scalar(value)}),variable=variableId=>({type:'variable',variableId}),control=nodeId=>({type:'controlValue',nodeId});
const unary=(operation,operand)=>({type:'unary',operation,operand}),binary=(operation,left,right)=>({type:'binary',operation,left,right});
const conditional=(condition,thenValue,elseValue)=>({type:'if',condition,then:thenValue,else:elseValue});
const set=(variableId,expression)=>({type:'setVariable',variableId,expression}),branch=(condition,thenActions,elseActions=[])=>({type:'if',condition,thenActions,elseActions});
const and=(left,right)=>binary(0,left,right),equal=(left,right)=>binary(2,left,right),notEmpty=nodeId=>unary(0,unary(1,control(nodeId)));
const navigate=screenId=>({type:'navigate',screenId});

export async function createPrototypeBehaviorGallery(url,bearer,fetcher=fetch){
  const documentId=randomUUID(),pageId=randomUUID(),base='/api/v1/documents/'+documentId,headers={Authorization:'Bearer '+bearer,'Content-Type':'application/json'};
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
  async function screen(name,width=1000,height=800){
    const screenId=randomUUID();await command('add-screen',{pageId,screenId,name,dimensions:{width,height}});return screenId;
  }
  async function add(parentId,kind,name,x,y,width,height,properties={}){
    const nodeId=randomUUID();await command('add-node',{nodeId,parentId,kind,name,properties:{...geom(x,y,width,height),...properties}});return nodeId;
  }
  async function define(name,initial){
    const id=randomUUID();await command('create-variable',{expectedRevision:revision,variable:{id,name,type:scalar(initial).type,initialValue:scalar(initial),allowNull:false}});return id;
  }
  const bind=(nodeId,property,expression)=>command('set-property-binding',{expectedRevision:revision,nodeId,property,expression});
  const scenario=(screenId,nodeId,event,actions)=>command('create-scenario',{expectedRevision:revision,scenario:{id:randomUUID(),screenId,nodeId,event,actions}});
  const title=(parent,name,x,y,w)=>add(parent,'Text',name,x,y,w,28,{text:t(name),fontSize:n(19),fontWeight:e('Bold')});
  const label=(parent,name,text,x,y,w,h=28)=>add(parent,'Text',name,x,y,w,h,{text:t(text),fontSize:n(14)});
  const button=(parent,name,x,y,w=130)=>add(parent,'Button',name,x,y,w,36,{text:t(name)});
  const frame=(parent,name,x,y,w,h,extra={})=>add(parent,'Frame',name,x,y,w,h,{layout:e('Free'),backgroundColor:color(248,250,252),borderColor:color(207,215,226),borderWidth:n(1),cornerRadius:n(8),...extra});
  await send('/api/v1/documents','POST',{documentId,name:'Prototype Behavior Gallery'});
  await command('add-page',{pageId,name:'Behavior gallery'});
  const main=await screen('Prototype Behavior Gallery');
  const dialog=await screen('Delete confirmation',320,220),wizardA=await screen('Wizard · Step 2',420,260),wizardB=await screen('Wizard · Complete',420,260);
  const overlay=await screen('Independent overlay',260,220);
  const variables={counter:await define('counter',0),step:await define('currentStep',1),global:await define('sharedValue',0),deleted:await define('deleted',false)};
  const controls={};
  await title(main,'Prototype Behavior Gallery',20,8,960);

  const form=await frame(main,'Form Validation',20,46,310,218);
  await title(form,'Form validation',12,6,280);
  controls.name=await add(form,'TextInput','Name',12,38,280,34,{placeholder:t('Name')});
  controls.email=await add(form,'TextInput','Email',12,79,280,34,{placeholder:t('Email')});
  controls.terms=await add(form,'Checkbox','Accept terms',12,120,280,34,{text:t('Accept terms')});
  controls.submit=await button(form,'Submit',12,163,280);
  await bind(controls.submit,'enabled',and(and(notEmpty(controls.name),notEmpty(controls.email)),control(controls.terms)));

  const deletion=await frame(main,'Delete Confirmation',345,46,310,218);
  await title(deletion,'Delete confirmation',12,6,280);
  controls.openDelete=await button(deletion,'Delete repository…',12,45,280);
  controls.deleteResult=await label(deletion,'Delete result','Not deleted',12,94,280);
  await bind(controls.deleteResult,'text',conditional(variable(variables.deleted),literal('Deleted (demo)'),literal('Not deleted')));
  await scenario(main,controls.openDelete,0,[{type:'openOverlay',screenId:dialog,configuration:{modal:true,outsideClickPolicy:1}}]);
  await title(dialog,'Delete repository',12,8,296);
  await label(dialog,'Instructions','Type acme/design-system to confirm.',12,43,296);
  controls.confirm=await add(dialog,'TextInput','Confirmation',12,78,296,36,{placeholder:t('acme/design-system')});
  controls.cancel=await button(dialog,'Cancel',12,134);
  controls.delete=await button(dialog,'Delete',178,134,130);
  await bind(controls.delete,'enabled',equal(control(controls.confirm),literal('acme/design-system')));
  await scenario(dialog,controls.cancel,0,[{type:'closeOverlay'}]);
  await scenario(dialog,controls.delete,0,[set(variables.deleted,literal(true)),{type:'closeOverlay'}]);

  const advanced=await frame(main,'Advanced Settings',670,46,310,218,{layout:e('Vertical'),gap:n(8),paddingTop:n(8),paddingLeft:n(12),paddingRight:n(12)});
  await title(advanced,'Advanced settings',0,0,280);
  controls.advanced=await add(advanced,'Switch','Show advanced',0,0,280,34,{text:t('Advanced settings')});
  controls.advancedPanel=await frame(advanced,'Advanced options',0,0,280,62,{backgroundColor:color(225,234,248)});
  await label(controls.advancedPanel,'Advanced option','Extra configuration',10,10,250);
  controls.advancedFooter=await label(advanced,'Footer','Always visible',0,0,280);
  await bind(controls.advancedPanel,'visible',control(controls.advanced));

  const checkout=await frame(main,'Checkout',20,280,310,280,{layout:e('Vertical'),gap:n(7),paddingTop:n(8),paddingLeft:n(12),paddingRight:n(12)});
  await title(checkout,'Checkout',0,0,280);
  controls.delivery=await add(checkout,'Select','Delivery',0,0,280,34,{options:t('standard=Standard €5\nexpress=Express €12\npickup=Store pickup'),value:t('standard'),allowEmpty:b(false)});
  controls.address=await add(checkout,'TextInput','Delivery address',0,0,280,34,{placeholder:t('Delivery address')});
  controls.quantity=await add(checkout,'NumericInput','Quantity',0,0,280,34,{minimum:n(1),maximum:n(10),step:n(1),value:n(1)});
  controls.total=await label(checkout,'Total','',0,0,280,32);
  await bind(controls.address,'visible',unary(0,equal(control(controls.delivery),literal('pickup'))));
  const price=binary(8,binary(10,control(controls.quantity),literal(24)),conditional(equal(control(controls.delivery),literal('standard')),literal(5),conditional(equal(control(controls.delivery),literal('express')),literal(12),literal(0))));
  await bind(controls.total,'text',binary(12,literal('Total €'),unary(4,price)));

  const counter=await frame(main,'Counter & Progress',345,280,310,280);
  await title(counter,'Counter & progress',12,6,280);
  controls.minus=await button(counter,'−',12,52,80);
  controls.plus=await button(counter,'+',206,52,80);
  controls.count=await label(counter,'Counter value','0',102,52,95,36);
  controls.progress=await add(counter,'ProgressBar','Progress',12,103,280,18,{minimum:n(0),maximum:n(5),value:n(0)});
  controls.resetCounter=await button(counter,'Reset counter',12,146,280);
  await bind(controls.minus,'enabled',binary(4,variable(variables.counter),literal(0)));
  await bind(controls.plus,'enabled',binary(6,variable(variables.counter),literal(5)));
  await bind(controls.count,'text',unary(4,variable(variables.counter)));
  await bind(controls.progress,'value',variable(variables.counter));
  await scenario(main,controls.minus,0,[set(variables.counter,binary(9,variable(variables.counter),literal(1)))]);
  await scenario(main,controls.plus,0,[set(variables.counter,binary(8,variable(variables.counter),literal(1)))]);
  await scenario(main,controls.resetCounter,0,[{type:'resetVariable',variableId:variables.counter}]);

  const wizard=await frame(main,'Multi-screen Wizard',670,280,310,280);
  await title(wizard,'Multi-screen wizard',12,6,280);
  controls.skip=await add(wizard,'Checkbox','Skip step 2',12,46,280,34,{text:t('Skip step 2')});
  controls.next=await button(wizard,'Next',12,95,280);
  await scenario(main,controls.next,0,[set(variables.step,literal(2)),branch(control(controls.skip),[set(variables.step,literal(3)),navigate(wizardB)],[navigate(wizardA)])]);
  await title(wizardA,'Step 2',12,12,390);
  controls.wizardStep=await label(wizardA,'Current step','',12,52,390);
  await bind(controls.wizardStep,'text',unary(4,variable(variables.step)));
  controls.wizardBack=await button(wizardA,'Back',12,100);
  controls.wizardNext=await button(wizardA,'Next',264,100);
  await scenario(wizardA,controls.wizardBack,0,[set(variables.step,literal(1)),navigate(main)]);
  await scenario(wizardA,controls.wizardNext,0,[set(variables.step,literal(3)),navigate(wizardB)]);
  await title(wizardB,'Complete',12,12,390);
  controls.completeStep=await label(wizardB,'Current step','',12,52,390);
  await bind(controls.completeStep,'text',unary(4,variable(variables.step)));
  controls.restart=await button(wizardB,'Reset wizard',12,100,390);
  await scenario(wizardB,controls.restart,0,[{type:'resetPreview'}]);

  const independent=await frame(main,'Independent Overlay Instances',20,576,960,192);
  await title(independent,'Independent Overlay instances',12,8,928);
  controls.openFirst=await button(independent,'Open first',12,49,220);
  controls.openSecond=await button(independent,'Open second',480,49,220);
  const config={modal:false,placementMode:2,placement:4,outsideClickPolicy:0,dismissOnEscape:false};
  for(const node of [controls.openFirst,controls.openSecond])
    await scenario(main,node,0,[{type:'openOverlay',screenId:overlay,configuration:{...config,placement:1}}]);
  await title(overlay,'Local / shared',12,6,236);
  controls.local=await add(overlay,'TextInput','Local value',12,38,236,34,{placeholder:t('Local value')});
  controls.localChoice=await add(overlay,'Select','Local choice',12,80,236,34,{options:t('a=Alpha\nb=Beta'),value:t('a')});
  controls.shared=await button(overlay,'Global +1',12,124,138);
  controls.sharedLabel=await label(overlay,'Shared value','0',164,124,84,36);
  await scenario(overlay,controls.shared,0,[set(variables.global,binary(8,variable(variables.global),literal(1)))]);
  await bind(controls.sharedLabel,'text',unary(4,variable(variables.global)));
  controls.closeLocal=await button(overlay,'Close',12,170,236);
  await scenario(overlay,controls.closeLocal,0,[{type:'closeOverlay'}]);
  return {documentId,revision,main,dialog,wizardA,wizardB,overlay,controls,variables};
}
if(process.argv[1]&&import.meta.url===pathToFileURL(process.argv[1]).href){
  const [url,bearer]=process.argv.slice(2);
  if(!url||!bearer)throw Error('Usage: node create-prototype-behavior-gallery.mjs <server-url> <bearer>');
  console.log(JSON.stringify(await createPrototypeBehaviorGallery(url,bearer),null,2));
}
