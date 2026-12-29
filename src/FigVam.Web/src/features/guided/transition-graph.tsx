import { useCallback, useEffect, useRef, useState, type CSSProperties } from 'react';
import { t } from '../../i18n/language';
import { clearComponentVisual } from '../../canvas/component-visual';
import { Button } from '../../ui/Button';
import type { GuideScreen, GuidedActions } from './guided-workspace';
import { graphEdgeText, graphFont, layoutTransitionGraph, type GraphLayout, type GraphPreset } from './transition-graph-layout';
import type { GraphAction, TransitionGraph } from './transition-graph-model';

type Selection={kind:'screen'|'edge';id:string};
type PreviewState='loading'|'ready'|'warning'|'error';
const presets:GraphPreset[]=['screens','balanced','transitions'];
const titleFor:Record<GraphPreset,string>={screens:'Screens',balanced:'Balanced',transitions:'Transitions'};

function ScreenThumbnail({screen,width,height,actions,force,onState}:{screen:GuideScreen;width:number;height:number;
  actions:GuidedActions;force:boolean;onState(id:string,state:PreviewState):void}){
  const element=useRef<HTMLDivElement>(null),[visible,setVisible]=useState(false),[state,setState]=useState<PreviewState>('loading');
  useEffect(()=>{
    if(visible||force)return;
    const target=element.current;
    if(!target)return;
    if(typeof IntersectionObserver==='undefined'){setVisible(true);return;}
    const observer=new IntersectionObserver(entries=>{if(entries.some(entry=>entry.isIntersecting)){setVisible(true);observer.disconnect();}},{rootMargin:'200px'});
    observer.observe(target);return()=>observer.disconnect();
  },[visible,force]);
  const load=visible||force;
  useEffect(()=>{
    if(!load||!element.current)return;
    const host=element.current,controller=new AbortController();
    setState('loading');onState(screen.id,'loading');
    void actions.graphPreview(screen,host,controller.signal).then(diagnostics=>{
      if(!controller.signal.aborted){
        const next=diagnostics.length?'warning':'ready';
        setState(next);onState(screen.id,next);
      }
    }).catch(()=>{
      if(!controller.signal.aborted){clearComponentVisual(host);setState('error');onState(screen.id,'error');}
    });
    return()=>{controller.abort();clearComponentVisual(host);};
  },[load,screen,actions,onState]);
  const scale=Math.min(width/screen.dimensions.width,height/screen.dimensions.height);
  return <div className="transition-thumbnail" style={{width,height}} data-preview-state={state}>
    <div ref={element} className="transition-thumbnail-host" aria-hidden="true"
      style={{width:screen.dimensions.width,height:screen.dimensions.height,transform:'scale('+scale+')'}}/>
    {state==='loading'&&<small>{t('Loading preview…')}</small>}
    {state==='error'&&<small>{t('Preview unavailable')}</small>}
    {state==='warning'&&<small className="transition-preview-warning" title={t('Preview has rendering diagnostics')}>!</small>}
  </div>;
}
function ActionDetails({items}:{items:GraphAction[]}){
  return <ul className="transition-action-details">{items.map(item=><li key={item.scenarioId+':'+item.path}>
    <strong>{item.trigger} · {item.event}</strong><div>{item.action}</div>{item.condition&&<div>{item.condition}</div>}
    <small>{t('Action')} {item.path}</small>
  </li>)}</ul>;
}
export function TransitionGraphView({actions,revision,title,startScreenId}:{actions:GuidedActions;revision:number;title?:string;startScreenId?:string}){
  const [graph,setGraph]=useState<TransitionGraph|null>(null),[layout,setLayout]=useState<GraphLayout|null>(null);
  const [preset,setPreset]=useState<GraphPreset>('balanced'),[zoom,setZoom]=useState(1),[error,setError]=useState('');
  const [selection,setSelection]=useState<Selection|null>(null),[printAll,setPrintAll]=useState(false),[paper,setPaper]=useState<'A4'|'A3'>('A4');
  const [previewStates,setPreviewStates]=useState<Record<string,PreviewState>>({});
  const scroll=useRef<HTMLDivElement>(null);
  const onState=useCallback((id:string,state:PreviewState)=>setPreviewStates(previous=>previous[id]===state?previous:{...previous,[id]:state}),[]);
  useEffect(()=>{
    const abort=new AbortController();
    setGraph(null);setLayout(null);setSelection(null);setPreviewStates({});setPrintAll(false);setError('');
    void actions.graph(abort.signal).then(value=>{if(!abort.signal.aborted)setGraph(value);}).catch(error=>{
      if(!abort.signal.aborted)setError(String(error instanceof Error?error.message:error));
    });
    return()=>{abort.abort();actions.disposeGraph();};
  },[actions,revision]);
  const guideEntry=graph?.nodes.some(node=>node.screen.id===startScreenId)?startScreenId:undefined;
  const entryId=guideEntry??graph?.nodes[0]?.screen.id;
  useEffect(()=>{
    let current=true;
    if(!graph?.nodes.length)return;
    setError('');
    const context=document.createElement('canvas').getContext('2d');
    if(context)context.font=graphFont;
    void layoutTransitionGraph(graph,preset,value=>context?.measureText(value).width??value.length*7,entryId).then(result=>{
      if(current)setLayout(result);
    }).catch(()=>{if(current)setError(t('Could not lay out transitions'));});
    return()=>{current=false;};
  },[graph,preset,entryId]);
  function fit(){
    if(!scroll.current||!layout)return;
    const width=scroll.current.clientWidth-16,height=scroll.current.clientHeight-16;
    setZoom(Math.max(.12,Math.min(1,width/layout.width,height/layout.height)));
    scroll.current.scrollTo(0,0);
  }
  useEffect(()=>{if(layout)fit();},[layout]);
  const finished=graph?.nodes.every(node=>['ready','warning','error'].includes(previewStates[node.screen.id]??''))??false;
  const failed=graph?.nodes.filter(node=>previewStates[node.screen.id]==='error').length??0;
  // Landscape page with 10 mm margins and space for the heading.
  const sheet=paper==='A4'?{w:277,h:180}:{w:400,h:263};
  const printScale=layout?Math.min(1,sheet.w*96/25.4/layout.width,sheet.h*96/25.4/layout.height):1;
  function print(){
    if(!finished){setPrintAll(true);return;}
    window.print();
  }
  const chosenNode=selection?.kind==='screen'?graph?.nodes.find(node=>node.screen.id===selection.id):undefined;
  const chosenEdge=selection?.kind==='edge'?graph?.edges.find(edge=>edge.id===selection.id):undefined;
  const graphStyle={'--graph-print-scale':printScale} as CSSProperties;
  return <section className="transition-graph" aria-label={t('Transition graph')} style={graphStyle} data-paper={paper}>
    <div className="transition-graph-toolbar">
      <strong>{t('Transition graph')}</strong>
      <label>{t('Balance')} <select value={preset} onChange={event=>setPreset(event.currentTarget.value as GraphPreset)}>
        {presets.map(value=><option key={value} value={value}>{t(titleFor[value])}</option>)}</select></label>
      <div role="group" aria-label={t('Zoom')} className="transition-zoom">
        <Button aria-label={t('Zoom out')} disabled={!layout||zoom<=.12} onClick={()=>setZoom(value=>Math.max(.12,value/1.2))}>−</Button>
        <span>{Math.round(zoom*100)}%</span>
        <Button aria-label={t('Zoom in')} disabled={!layout||zoom>=2} onClick={()=>setZoom(value=>Math.min(2,value*1.2))}>+</Button>
        <Button disabled={!layout} onClick={fit}>{t('Fit')}</Button>
      </div>
      <label>{t('Paper')} <select value={paper} onChange={event=>setPaper(event.currentTarget.value==='A3'?'A3':'A4')}>{(['A4','A3'] as const).map(size=><option key={size}>{size}</option>)}</select></label>
      <Button disabled={!layout||!!error||printAll&&!finished} onClick={print}>{!finished&&printAll?t('Preparing previews…'):t('Print')}</Button>
    </div>
    <p className="transition-graph-description">{t('Authored navigation and overlays. Demonstration steps are not routes.')} {entryId&&' ▶ '+t(guideEntry?'Demonstration start':'First screen')}</p>
    {printAll&&finished&&<p role="status" className="transition-graph-description">{failed?t('{0} previews unavailable; print includes marked placeholders.',failed):t('Previews prepared. Select Print to open print preview.')}</p>}
    {layout&&printScale<.6&&<p role="status" className="transition-graph-description">{t('Print fit {0}%: choose larger paper or a more compact balance for legibility.',Math.round(printScale*100))}</p>}
    {error&&<p role="alert">{error}</p>}
    {!graph&&!error&&<p>{t('Loading transition graph…')}</p>}
    {graph&&!graph.nodes.length&&<p>{t('No screens')}</p>}
    {graph&&layout&&<><h2 className="transition-print-title">{title?title+' · ':''}{t('Transition graph')} · {graph.nodes.length} {t('Screens')} · {graph.edges.length} {t('Routes')}{entryId&&' · ▶ '+t(guideEntry?'Demonstration start':'First screen')}</h2>
      <div ref={scroll} className="transition-graph-scroll" tabIndex={0} aria-label={t('Transition graph canvas')}>
        <div className="transition-graph-size" style={{width:layout.width*zoom,height:layout.height*zoom}}>
          <div className="transition-graph-world" style={{width:layout.width,height:layout.height,transform:'scale('+zoom+')'}}>
            <svg className="transition-graph-routes" width={layout.width} height={layout.height} aria-hidden="true">
              <defs><marker id="transition-arrow" markerWidth="8" markerHeight="8" refX="7" refY="4" orient="auto" markerUnits="userSpaceOnUse"><path d="M0 0 L8 4 L0 8 Z" fill="context-stroke"/></marker></defs>
              {layout.edges.map(edge=>{
                const source=graph.edges.find(item=>item.id===edge.id)!;
                return <g key={edge.id} data-overlay={source.kind==='openOverlay'} data-selected={selection?.id===edge.id}>
                  {edge.paths.map((path,index)=><path key={index} d={path} fill="none" markerEnd="url(#transition-arrow)"/>)}
                </g>;
              })}
            </svg>
            {layout.nodes.map(node=>{
              const data=graph.nodes.find(item=>item.screen.id===node.id)!;
              return <article className="transition-graph-card" key={node.id} data-screen-id={node.id} data-overlay={data.overlay}
                data-selected={selection?.id===node.id} data-entry={node.id===entryId} style={{left:node.x,top:node.y,width:node.width,height:node.height}}>
                <button className="transition-card-title" aria-pressed={selection?.id===node.id} title={data.screen.label+(node.id===entryId?' · '+t(guideEntry?'Demonstration start':'First screen'):'')}
                  onClick={()=>setSelection({kind:'screen',id:node.id})}>{node.title.join('\n')}</button>
                <ScreenThumbnail screen={data.screen} actions={actions} width={node.previewWidth} height={node.previewHeight} force={printAll} onState={onState}/>
                <div className="transition-card-meta">{data.overlay&&<span>{t('Overlay')}</span>}<span>{t('{0} local actions',data.local.length)}</span></div>
              </article>;
            })}
            {layout.edges.map(edge=>{
              const data=graph.edges.find(item=>item.id===edge.id)!;
              return <button key={edge.id} className="transition-edge-label" data-overlay={data.kind==='openOverlay'} aria-pressed={selection?.id===edge.id}
                title={graphEdgeText(data)} onClick={()=>setSelection({kind:'edge',id:edge.id})}
                style={{left:edge.label.x,top:edge.label.y,width:edge.label.width,height:edge.label.height}}>{edge.label.lines.join('\n')}</button>;
            })}
          </div>
        </div>
      </div>
      <div className="transition-graph-details" aria-live="polite">
        {chosenNode?<><strong>{chosenNode.screen.label}</strong> <Button onClick={()=>actions.openGraphScreen(chosenNode.screen)}>{t("Open in editor")}</Button><ActionDetails items={chosenNode.local}/>{!chosenNode.local.length&&<p>{t('No local actions')}</p>}</>:
          chosenEdge?<><strong>{graph.nodes.find(node=>node.screen.id===chosenEdge.source)?.screen.label} → {graph.nodes.find(node=>node.screen.id===chosenEdge.target)?.screen.label}</strong>
            <ActionDetails items={chosenEdge.actions}/></>:<p>{t('Select a screen or transition to inspect actions.')}</p>}
      </div>
    </>}
  </section>;
}
