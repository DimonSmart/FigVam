import { useState } from 'react';
import { Button } from '../../ui/Button';
import type { PlaygroundChromeState } from '../../canvas/chrome-contracts';
import type { components } from '../../api/schema.generated';
type S=components['schemas'];
type Item=S['ComponentPlaygroundSlotItem'];
type Settings=S['ComponentPlaygroundStart'];

export function PlaygroundSlotsPanel({state,configure,highlightSlot,loadMore}:{state:PlaygroundChromeState;configure(patch:Partial<Settings>):void;highlightSlot(id:string):void;loadMore():void}){
  const [kinds,setKinds]=useState<Record<string,string>>({});
  const definition=state.definition,c=state.configuration;
  const initial=(id:string):Item[]=>(state.sourceInstance?.slotContent[id]??[]).map(itemId=>({itemId,kind:'Source'}));
  const slots=Object.fromEntries(definition.slots.map(slot=>[slot.id,c.slots?.[slot.id]??initial(slot.id)]));
  const available=(state.slotComponents??[]).filter(d=>d.id!==definition.id&&!d.controlTemplate);
  const assets=[...state.resources?.assets.values()??[]].filter(a=>a.width>0&&a.height>0);
  const setSlot=(id:string,items:Item[])=>configure({slots:{...slots,[id]:items}});
  const replace=(id:string,index:number,patch:Partial<Item>)=>setSlot(id,(slots[id]??[]).map((item,i)=>i===index?{...item,...patch}:item));
  const count=Object.values(slots).reduce((n,items)=>n+items.length,0);
  function add(id:string,kind:string){
    const item:Item={itemId:crypto.randomUUID(),kind};
    if(kind==='Text')item.text='Sample text';
    if(kind==='Frame'){item.width=120;item.height=60;}
    if(kind==='Image'){if(!assets[0])return;item.assetId=assets[0].id;}
    if(kind==='Component'){if(!available[0])return;item.definitionId=available[0].id;}
    setSlot(id,[...(slots[id]??[]),item]);
  }
  return <fieldset><legend>Слоты ({definition.slots.length})</legend>
    {definition.slots.map(slot=>{
      const items=slots[slot.id]??[],kind=kinds[slot.id]??'Text';
      return <fieldset key={slot.id}><legend>{slot.name}</legend>
        <Button type="button" aria-pressed={state.slotHighlight===slot.id} onClick={()=>highlightSlot(slot.id)}>Показать область {slot.name}</Button>
        {state.slotHighlight===slot.id&&!state.slotVisualNodes?.[slot.id]?.length&&<small role="status">Область слота не видна в текущей конфигурации.</small>}
        {!items.length&&<small>Пустой слот</small>}
        {items.map((item,index)=>{
          const nested=available.find(d=>d.id===item.definitionId);
          return <div key={item.itemId} className="node-property">
            <strong>{item.kind==='Source'?'Исходный элемент':item.kind} {index+1}</strong>
            {item.kind==='Text'&&<label>Текст<input value={item.text??''} onChange={e=>replace(slot.id,index,{text:e.target.value})}/></label>}
            {item.kind==='Frame'&&(['width','height'] as const).map(axis=><label key={axis}>{axis==='width'?'Ширина':'Высота'}<input type="number" min={1} max={10000} value={item[axis]??(axis==='width'?120:60)} onChange={e=>{const value=Number(e.target.value);if(value>0&&value<=10000)replace(slot.id,index,{[axis]:value});}}/></label>)}
            {item.kind==='Image'&&<label>Изображение<select value={item.assetId??''} onChange={e=>replace(slot.id,index,{assetId:e.target.value})}>{assets.map((a,i)=><option key={a.id} value={a.id}>Image {i+1} · {a.width}×{a.height}</option>)}</select></label>}
            {item.kind==='Component'&&<><label>Компонент<select value={item.definitionId??''} onChange={e=>replace(slot.id,index,{definitionId:e.target.value,variantId:null})}>{available.map(d=><option key={d.id} value={d.id}>{d.name}</option>)}</select></label>
              <label>Вариант<select value={item.variantId??''} onChange={e=>replace(slot.id,index,{variantId:e.target.value||null})}><option value="">Base</option>{nested?.variants.map(v=><option key={v.id} value={v.id}>{v.name}</option>)}</select></label></>}
            <div><Button disabled={index===0} aria-label={'Выше: '+slot.name+' '+(index+1)} onClick={()=>{const next=[...items];[next[index-1],next[index]]=[next[index]!,next[index-1]!];setSlot(slot.id,next);}}>↑</Button>
              <Button disabled={index===items.length-1} aria-label={'Ниже: '+slot.name+' '+(index+1)} onClick={()=>{const next=[...items];[next[index],next[index+1]]=[next[index+1]!,next[index]!];setSlot(slot.id,next);}}>↓</Button>
              <Button onClick={()=>setSlot(slot.id,items.filter((_,i)=>i!==index))}>Удалить</Button></div>
            {definition.slots.length>1&&<label>Переместить в<select value="" onChange={e=>{const target=e.target.value;if(target)configure({slots:{...slots,[slot.id]:items.filter((_,i)=>i!==index),[target]:[...(slots[target]??[]),item]}});}}><option value="">Выберите слот</option>{definition.slots.filter(s=>s.id!==slot.id).map(s=><option key={s.id} value={s.id}>{s.name}</option>)}</select></label>}
          </div>;
        })}
        <label>Демонстрационный элемент<select value={kind} onChange={e=>setKinds(v=>({...v,[slot.id]:e.target.value}))}><option>Text</option><option>Frame</option><option disabled={!assets.length}>Image</option><option disabled={!available.length}>Component</option></select></label>
        <Button disabled={count>=64||kind==='Image'&&!assets.length||kind==='Component'&&!available.length} onClick={()=>add(slot.id,kind)}>Добавить в {slot.name}</Button>
        <Button disabled={!items.length} onClick={()=>setSlot(slot.id,[])}>Очистить слот</Button>
        <Button onClick={()=>{const restored=initial(slot.id),ids=new Set(restored.map(i=>i.itemId));configure({slots:{...Object.fromEntries(Object.entries(slots).map(([id,list])=>[id,list.filter(i=>!ids.has(i.itemId))])),[slot.id]:restored}});}}>Восстановить слот</Button>
      </fieldset>;
    })}
    {state.slotComponentsError&&<small role="alert">{state.slotComponentsError}</small>}
    {state.slotComponentsLoading&&<small role="status">Загрузка компонентов…</small>}
    {(state.slotComponentsError||state.slotComponentsTotal!==undefined&&state.slotComponentsTotal>(state.slotComponents?.length??0))&&<Button disabled={state.slotComponentsLoading} onClick={loadMore}>Загрузить ещё компоненты</Button>}
    <Button onClick={()=>configure({slots:null})}>Восстановить все слоты</Button>
  </fieldset>;
}
