import {t} from '../i18n/language';
import {Button} from './Button';
import {ColorPicker} from './ColorPicker';
import {ImagePicker} from '../features/assets/image-picker';
import type {ReactNode} from 'react';
import {blankPaint,blankShadow,newFill,readAppearance,upgradeAppearance,type AppearanceValue, type createAppearanceSpec} from './appearance-value';
import type {AppearanceEffect,ColorChannels,FillPaint,GradientStop} from '../core/tokens/token-model';
import type {RawValue} from './property-control-contract';
import type {EditKind} from './property-value';

type Spec=ReturnType<typeof createAppearanceSpec>;
type Choice=readonly [string,string];
const hex=(c:ColorChannels)=>'#'+[c.red,c.green,c.blue].map(v=>v.toString(16).padStart(2,'0')).join('');
const black:ColorChannels={red:0,green:0,blue:0,alpha:255};
function Label({label,children}:{label:string;children:ReactNode}){return <label>{label}{children}</label>;}
function Select({label,options,value,change}:{label:string;options:readonly Choice[];value:string;change:(value:string)=>void}){
 return <Label label={label}><select aria-label={label} value={value} onChange={e=>change(e.currentTarget.value)}>
   {options.map(([id,text])=><option key={id} value={id}>{text}</option>)}
   {!options.some(([id])=>id===value)&&<option value={value} disabled>{t("Unavailable ({0})",value)}</option>}
 </select></Label>;
}
function NumberField({label,value,min,max,change}:{label:string;value:number;min?:number;max?:number;change:(value:number)=>void}){
 return <Label label={label}><input key={value} aria-label={label} type="number" step="any" min={min} max={max} defaultValue={value}
   onBlur={e=>{const n=e.currentTarget.valueAsNumber;if(Number.isFinite(n)&&e.currentTarget.validity.valid)change(n);else e.currentTarget.value=String(value);}}
   onKeyDown={e=>{if(e.key==='Enter'){e.preventDefault();e.currentTarget.blur();}}}/></Label>;
}
function ColorField({label,value,change,disabled}:{label:string;value:ColorChannels;change:(v:ColorChannels)=>void;disabled:boolean}){
 return <div className="appearance-color"><ColorPicker label={label} value={hex(value)} disabled={disabled} onCommit={str=>change({...value,red:parseInt(str.slice(1,3),16),green:parseInt(str.slice(3,5),16),blue:parseInt(str.slice(5,7),16)})}/>
 <NumberField label={label+' · '+t("Alpha (0–255)")} value={value.alpha} min={0} max={255} change={alpha=>change({...value,alpha:Math.round(alpha)})}/></div>;
}
function PaintFields({paint,spec,change,disabled}:{paint:FillPaint;spec:Spec;change:(paint:FillPaint)=>void;disabled:boolean}){
 const choices:Choice[]=[['solid',t("Solid")],['linear',t("Linear gradient")],['radial',t("Radial gradient")],['image',t("Image")]];
 const images:Choice[]=[...spec.model.assets.values()].filter(a=>!a.contentType||a.contentType.startsWith('image/')).map(a=>[a.id,`${a.width} × ${a.height} · ${a.id}`]);
 const colorChoices:Choice[]=[['',t("Direct color")],...spec.choices('Color')];
 const stops=():GradientStop[]=>[{position:0,color:black},{position:1,color:{red:255,green:255,blue:255,alpha:255}}];
 function setType(kind:string){
   switch(kind){
     case 'solid':change(blankPaint());break;
     case 'linear':change({kind:'linear',angle:90,stops:stops()});break;
     case 'radial':change({kind:'radial',centerX:.5,centerY:.5,stops:stops()});break;
     case 'image':if(images[0])change({kind:'image',assetId:images[0][0],fit:'Cover',focalX:.5,focalY:.5});break;
   }
 }
 return <>
 <Select label={t("Paint")} options={images.length?choices:choices.filter(([id])=>id!=='image')} value={paint.kind} change={setType}/>
 {paint.kind==='solid'?<>
   <Select label={t("Color source")} options={colorChoices} value={paint.colorTokenId??''} change={id=>change(id?{kind:'solid',colorTokenId:id}:{kind:'solid',color:black})}/>
   {!paint.colorTokenId&&<ColorField label={t("Fill color")} value={paint.color??black} change={color=>change({kind:'solid',color})} disabled={disabled}/>}
 </>:paint.kind==='image'?<>
   <ImagePicker label={t("Image asset")} choices={images} value={paint.assetId} disabled={disabled} change={assetId=>change({...paint,assetId})}/>
   <Select label={t("Fit")} options={['Cover','Contain','Stretch'].map(v=>[v,v] as const)} value={paint.fit} change={fit=>change({...paint,fit:fit as 'Cover'|'Contain'|'Stretch'})}/>
   {paint.fit==='Cover'&&<><NumberField label={t("Focal X (0\u20131)")} value={paint.focalX} min={0} max={1} change={focalX=>change({...paint,focalX})}/>
   <NumberField label={t("Focal Y (0\u20131)")} value={paint.focalY} min={0} max={1} change={focalY=>change({...paint,focalY})}/></>}
 </>:<>
   {paint.kind==='linear'?<NumberField label={t("Angle (\u00b0)")} value={paint.angle} change={angle=>change({...paint,angle})}/>:<>
    <NumberField label={t("Center X (0\u20131)")} value={paint.centerX} min={0} max={1} change={centerX=>change({...paint,centerX})}/>
    <NumberField label={t("Center Y (0\u20131)")} value={paint.centerY} min={0} max={1} change={centerY=>change({...paint,centerY})}/></>}
   {paint.stops.map((stop,index)=>{
     const edit=(patch:GradientStop)=>change({...paint,stops:paint.stops.map((s,i)=>i===index?patch:s)});
     return <fieldset key={index}><legend>{t("Stop {0}",index+1)}</legend>
      <NumberField label={t("Position (0\u20131)")} value={stop.position} min={0} max={1} change={position=>edit({...stop,position})}/>
      <Select label={t("Color source")} options={colorChoices} value={stop.tokenId??''} change={id=>edit(id?{position:stop.position,tokenId:id}:{position:stop.position,color:black})}/>
      {!stop.tokenId&&<ColorField label={t("Stop color")} value={stop.color??black} disabled={disabled} change={color=>edit({...stop,color})}/>}
      <Button type="button" disabled={paint.stops.length<=2} onClick={()=>change({...paint,stops:paint.stops.filter((_,i)=>i!==index)})}>{t("Remove stop")}</Button>
     </fieldset>;
   })}
   <Button type="button" disabled={paint.stops.length>=16} onClick={()=>change({...paint,stops:[...paint.stops,{position:.5,color:black}]})}>{t("Add stop")}</Button>
 </>}
 </>;
}
function EffectFields({effect,spec,change,disabled}:{effect:AppearanceEffect;spec:Spec;change:(v:AppearanceEffect)=>void;disabled:boolean}){
 return <>
 <Select label={t("Effect")} value={effect.kind==='shadow'?(effect.inner?'inner':'outer'):(effect.background?'background':'layer')}
 options={[['outer',t("Outer shadow")],['inner',t("Inner shadow")],['layer',t("Layer blur")],['background',t("Background blur")]]}
 change={kind=>change(kind==='outer'||kind==='inner'?{kind:'shadow',inner:kind==='inner',...(effect.kind==='shadow'?(effect.tokenId?{tokenId:effect.tokenId}:{shadow:effect.shadow}):{shadow:blankShadow()})}:
 {kind:'blur',background:kind==='background',...(effect.kind==='blur'?(effect.tokenId?{tokenId:effect.tokenId}:{radius:effect.radius}):{radius:4})})}/>
 <Select label={t("Effect source")} value={effect.tokenId??''} options={[['',t("Direct value")],...spec.choices(effect.kind==='shadow'?'Shadow':'Dimension')]}
 change={id=>change(effect.kind==='shadow'?{kind:'shadow',inner:effect.inner,...(id?{tokenId:id}:{shadow:blankShadow()})}:{kind:'blur',background:effect.background,...(id?{tokenId:id}:{radius:4})})}/>
 {!effect.tokenId&&effect.kind==='blur'&&<NumberField label={t("Radius")} value={effect.radius??0} min={0} max={256} change={radius=>change({...effect,radius})}/>}
 {!effect.tokenId&&effect.kind==='shadow'&&(()=>{
   const shadow=effect.shadow??blankShadow();return <>
   {([['offsetX','X',-1024,1024],['offsetY','Y',-1024,1024],['blurRadius',t("Blur"),0,256],['spreadRadius',t("Spread"),-256,256]] as const).map(([field,label,min,max])=>
    <NumberField key={field} label={label} value={shadow[field]} min={min} max={max} change={v=>change({...effect,shadow:{...shadow,[field]:v}})}/>)}
   <ColorField label={t("Shadow color")} disabled={disabled} value={shadow.color} change={color=>change({...effect,shadow:{...shadow,color}})}/>
   </>;
 })()}
 </>;
}
export function AppearanceEditor({spec,raw,disabled,onEdit}:{spec:Spec;raw:RawValue;disabled:boolean;onEdit:(raw:RawValue,kind:EditKind)=>void}){
 const value=readAppearance(raw),commit=(next:AppearanceValue)=>onEdit(JSON.stringify(next),'discrete');
 if(!value)return <Button type="button" disabled={disabled} onClick={()=>commit(upgradeAppearance(spec.mode==='effects'?'effects':'fills',spec.legacy??(()=>null)))}>{spec.mode==='effects'?t("Use effect layers"):t("Use fill layers")}</Button>;
 if(value.type==='fill')return <fieldset disabled={disabled}><PaintFields paint={value.paint} spec={spec} disabled={disabled} change={paint=>commit({type:'fill',paint})}/></fieldset>;
 const edit=<T,>(layers:readonly T[],index:number,next:T)=>layers.map((layer,i)=>i===index?next:layer);
 const order=(index:number,delta:number)=>{
   if(value.type==='fills'){
     const layers=[...value.layers];[layers[index],layers[index+delta]]=[layers[index+delta]!,layers[index]!];commit({...value,layers});
   }else{
     const layers=[...value.layers];[layers[index],layers[index+delta]]=[layers[index+delta]!,layers[index]!];commit({...value,layers});
   }
 };
 const remove=(index:number)=>{if(value.type==='fills')commit({...value,layers:value.layers.filter((_,i)=>i!==index)});else commit({...value,layers:value.layers.filter((_,i)=>i!==index)});};
 return <fieldset className="appearance-stack" disabled={disabled}><legend>{spec.label} · {value.layers.length}</legend>
   <small>{t("Layers override legacy values even when empty. Reset the collection to restore legacy appearance.")}</small>
   {value.layers.map((item,index)=><details key={item.id} open={value.layers.length===1||undefined}><summary>{index+1}. {'paint' in item?item.paint?.kind??t("Token"):'effect' in item?item.effect.kind:t("Token")} {!item.enabled?'('+t("Disabled")+')':''}</summary>
    <label><input type="checkbox" checked={item.enabled} onChange={e=>{
      const enabled=e.currentTarget.checked;
      if(value.type==='fills')commit({...value,layers:edit(value.layers,index,{...value.layers[index]!,enabled})});
      else commit({...value,layers:edit(value.layers,index,{...value.layers[index]!,enabled})});
    }}/> {t("Enabled")}</label>
    <div className="appearance-layer-actions">
     <Button type="button" disabled={index===0} aria-label={t("Move layer up")} onClick={()=>order(index,-1)}>↑</Button>
     <Button type="button" disabled={index===value.layers.length-1} aria-label={t("Move layer down")} onClick={()=>order(index,1)}>↓</Button>
     <Button type="button" aria-label={t("Remove layer")} onClick={()=>remove(index)}>×</Button>
    </div>
    {value.type==='fills'?(()=>{
      const layer=value.layers[index]!;
      const change=(next:typeof layer)=>commit({...value,layers:edit(value.layers,index,next)});
      const {id,enabled}=layer;
      return <>
       <Select label={t("Fill source")} value={layer.tokenId??''} options={[['',t("Direct paint")],...spec.choices('Fill')]} change={tokenId=>change(tokenId?{id,enabled,tokenId}:{id,enabled,paint:blankPaint()})}/>
       {!layer.tokenId&&<PaintFields paint={layer.paint??blankPaint()} spec={spec} disabled={disabled} change={paint=>change({id,enabled,paint})}/>}
      </>;
    })():<EffectFields effect={value.layers[index]!.effect} spec={spec} disabled={disabled} change={effect=>commit({...value,layers:edit(value.layers,index,{...value.layers[index]!,effect})})}/>}
   </details>)}
   <Button type="button" disabled={value.layers.length>=16} onClick={()=>{
     if(value.type==='fills')commit({...value,layers:[...value.layers,newFill()]});
     else commit({...value,layers:[...value.layers,{id:crypto.randomUUID(),enabled:true,effect:{kind:'shadow',inner:false,shadow:blankShadow()}}]});
   }}>{value.type==='fills'?t("Add fill"):t("Add effect")}</Button>
 </fieldset>;
}
