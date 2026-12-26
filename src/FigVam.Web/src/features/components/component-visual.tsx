import { t as translate } from "../../i18n/language";
import { useEffect, useLayoutEffect, useRef, useState } from 'react';
import { ImageOff } from 'lucide-react';
import { Button } from '../../ui/Button';
import { clearComponentVisual, fitComponentVisual, mountComponentVisual, type ComponentVisualData, type ComponentVisualLoader, type VisualContext } from '../../canvas/component-visual';

export interface VisualProps {
  loader:ComponentVisualLoader; context:VisualContext|null; id:string; variant?:string|null;
  instanceId?:string;actual?:boolean; large?:boolean; priority?:number; expanded?:boolean; compactCaption?:boolean; visualKey?:string; highlightedIds?:readonly string[]; onData?(data:ComponentVisualData|null):void;
}
export function ComponentVisual({loader,context,id,visualKey='',variant=null,instanceId,actual=false,large=false,priority=1,expanded=false,compactCaption=false,highlightedIds,onData}:VisualProps){
  const host=useRef<HTMLDivElement>(null),viewport=useRef<HTMLDivElement>(null);
  const mounted=useRef<string|null>(null);
  const [visible,setVisible]=useState(false),[status,setStatus]=useState<'loading'|'ready'|'empty'|'error'>('loading');
  const [diagnostics,setDiagnostics]=useState<string[]>([]),[retry,setRetry]=useState(0);
  const [size,setSize]=useState<{width:number;height:number}|null>(null);
  const callback=useRef(onData);callback.current=onData;
  const documentId=context?.documentId,revision=context?.revision,theme=context?.theme;
  const identity=JSON.stringify([documentId,theme,id,variant,instanceId,visualKey||revision,retry]);
  useEffect(()=>{
    if(large){setVisible(true);return;}
    const target=viewport.current;if(!target)return;
    const observer=new IntersectionObserver(entries=>setVisible(entries.some(e=>e.isIntersecting)),{rootMargin:'60px'});
    observer.observe(target);return()=>observer.disconnect();
  },[large]);
  const geometry=useRef<{width:number;height:number;content:HTMLElement}|null>(null);
  const actualRef=useRef(actual);actualRef.current=actual;
  function fit(){
    const result=geometry.current,view=viewport.current,node=host.current;
    if(!result||!view||!node)return;
    fitComponentVisual(node,view,result,actualRef.current);
  }
  useEffect(()=>{
    const target=viewport.current;if(!target)return;
    const observer=new ResizeObserver(fit);observer.observe(target);return()=>observer.disconnect();
  },[]);
  useEffect(()=>{fit();},[actual,size]);
  useEffect(()=>{
    const ids=new Set(highlightedIds??[]);
    for(const node of host.current?.querySelectorAll<HTMLElement>('[data-visual-node]')??[]){
      const highlighted=ids.has(node.dataset.visualNode??'');
      node.toggleAttribute('data-component-slot-highlight',highlighted);
    }
  },[highlightedIds,status,size]);
  useLayoutEffect(()=>{
    const target=host.current;if(!target)return;
    if(visible&&mounted.current===identity)return;
    const controller=new AbortController();mounted.current=null;
    setStatus('loading');setDiagnostics([]);setSize(null);geometry.current=null;callback.current?.(null);clearComponentVisual(target);
    if(visible&&documentId&&revision!==undefined&&theme){
      void loader.load({documentId,revision,theme},id,variant,controller.signal,large?3:priority,visualKey,instanceId)
        .then(async data=>{
          controller.signal.throwIfAborted();
          const result=await mountComponentVisual(target,data,controller.signal);
          if(controller.signal.aborted)return;
          mounted.current=identity;callback.current?.(data);
          geometry.current=result;setSize({width:result.width,height:result.height});setDiagnostics(result.diagnostics);setStatus(result.empty?'empty':'ready');fit();
        }).catch(error=>{if(!controller.signal.aborted){clearComponentVisual(target);setDiagnostics([error instanceof Error?error.message:String(error)]);setStatus('error');}});
    }
    return()=>controller.abort();
  },[loader,documentId,revision,theme,id,variant,instanceId,visible,large,visualKey,retry,identity,priority]);
  return <div className={'component-visual'+(large?' component-visual-large':'')+(expanded?' component-visual-expanded':'')}>
    <div ref={viewport} className={'component-visual-viewport'+(actual?' component-visual-actual':'')} aria-label={status==='error'?translate("Не удалось отобразить компонент"):translate("Визуальное представление компонента")}>
      <div ref={host} className="component-visual-host" aria-hidden="true"/>
      {status==='loading'&&<span className="component-visual-loading" aria-label={translate("Загрузка миниатюры")}/>}
      {status==='empty'&&<span className="component-visual-error">{large?translate("Нет видимого содержимого"):'—'}</span>}
      {status==='error'&&<span className="component-visual-error" title={translate("Не удалось отобразить компонент")}><ImageOff size={16}/>{large&&translate(" Не удалось отобразить компонент")}</span>}
    </div>
    {large&&diagnostics.length>0&&<details className="component-visual-diagnostics"><summary>{translate("Диагностика (")}{diagnostics.length})</summary><ul>{diagnostics.map(message=><li key={message}>{message}</li>)}</ul></details>}
    {large&&(status==='error'||diagnostics.length>0)&&<Button onClick={()=>setRetry(v=>v+1)}>{translate("Повторить визуализацию")}</Button>}
    {large&&size&&status!=='empty'&&<small className="component-visual-caption">{!compactCaption&&translate("Визуальные границы: ")}{Math.round(size.width*100)/100} × {Math.round(size.height*100)/100}{compactCaption&&" · "+(theme==="Dark"?translate("тёмная тема"):translate("светлая тема"))}</small>}
  </div>;
}
