import { t as translate } from "../i18n/language";
interface Point { x: number; y: number }
interface Screen { id: string; dimensions: { width: number; height: number }; guides?: readonly Guide[] }
export type GuideAction = 'create' | 'move' | 'delete' | 'import';
import type { CanvasChromeSink as CanvasChrome } from './chrome-contracts';
import { clampGuide, decodeGuides, defaultGridSettings, validGridStep, type Guide, type GuideAxis, type GridSettings } from './visual-geometry';
interface ViewportOptions {
  chrome:CanvasChrome;
  element: (id: string) => HTMLElement | null;
  getScreen: () => Screen | null | undefined;
  getFocusBounds?:()=>{x:number;y:number;width:number;height:number}|undefined;
  getSelectedScreen: () => string | null;
  getDocumentId: () => string | null;
  getRevision: () => number | null;
  canEditGuides: () => boolean;
  editGuides: (screenId: string, action: GuideAction, guides: readonly Guide[], revision: number, onAccepted?: () => void, onSettled?: () => void) => void;
  onBackgroundClick: () => void;
  cancelNodeGesture: () => void;
  onViewportChange: () => void;
  setPresenceCursor: (point: Point | null, screenId: string | null) => void;
}

export function createCanvasViewport({ chrome, element: lookup, getScreen, getFocusBounds=()=>undefined, getSelectedScreen, getDocumentId, getRevision, canEditGuides, editGuides, onBackgroundClick, cancelNodeGesture, onViewportChange, setPresenceCursor }: ViewportOptions) {
  const lifetime = new AbortController();
  const element = (id: string): HTMLElement => {
    const result = lookup(id);
    if (!result) throw new Error('Missing canvas element: ' + id);
    return result;
  };
  const signal = lifetime.signal;
  let fitFrame = 0;
  let viewport = { scale: 1, x: 0, y: 0 };
  let displayedScreen: string | null = null;
  let settings = {...defaultGridSettings};
  let guideScope:string|null=null;
  let guideDrag:{guide:Guide;line:HTMLButtonElement;pointer:number;start:number;position:number;scope:string;scale:number;limit:number;revision:number}|null=null;
  let guideFrame=0;
  const pendingGuides=new Map<string,Guide>();
  const attemptedMigration=new Map<string,number>();
  const guideElements=new Map<string,HTMLButtonElement>();
  const guideHost=element('canvas-manual-guides');
  const scope=()=>{const documentId=getDocumentId(),screenId=getSelectedScreen();return documentId&&screenId?`figvam:guides:${documentId}:${screenId}`:null;};
  function publishGuides(guides:readonly Guide[]){settings={...settings,guides};chrome.patch({grid:settings});paintGuides();}
  function submit(action:GuideAction,guides:readonly Guide[],revision=getRevision(),onAccepted?:()=>void,onSettled?:()=>void){
    const screen=getScreen();if(screen&&revision!==null&&canEditGuides())editGuides(screen.id,action,guides,revision,onAccepted,onSettled);else onSettled?.();
  }
  function migrateLegacy(key:string,revision:number){
    if(attemptedMigration.get(key)===revision)return;
    queueMicrotask(()=>{
      if(signal.aborted||scope()!==key||getRevision()!==revision||!canEditGuides()||attemptedMigration.get(key)===revision)return;
      const screen=getScreen();if(!screen)return;
      let raw:string|null;
      try{raw=localStorage.getItem(key);}catch{return;}
      if(raw===null)return;
      let legacy:Guide[];
      try{legacy=decodeGuides(JSON.parse(raw));}catch{return;}
      const uuid=/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
      legacy=legacy.filter(g=>uuid.test(g.id)&&g.id!=='00000000-0000-0000-0000-000000000000');
      const accepted=()=>{try{if(localStorage.getItem(key)===raw)localStorage.removeItem(key);}catch{/* Keep the legacy data if storage is unavailable. */}};
      if(!legacy.length)return;
      const missing=legacy.filter(g=>!screen.guides?.some(existing=>existing.id===g.id||existing.axis===g.axis&&existing.position===g.position));
      if(!missing.length){accepted();return;}
      attemptedMigration.set(key,revision);
      submit('import',missing,revision,accepted);
    });
  }
  function paintGuides(){
    if(guideDrag)return;
    guideHost.hidden=settings.guidesVisible===false;
    const live=new Set(settings.guides.map(guide=>guide.id));
    for(const [id,line] of guideElements)if(!live.has(id)){line.remove();guideElements.delete(id);}
    const screen=getScreen(),pending=guideScope?pendingGuides.get(guideScope):undefined;
    for(const guide of settings.guides){
      let line=guideElements.get(guide.id);
      if(!line){line=document.createElement('button');line.type='button';line.className='canvas-manual-guide';line.dataset.guideId=guide.id;line.dataset.axis=guide.axis;guideHost.append(line);guideElements.set(guide.id,line);}
      const limit=screen?(guide.axis==='x'?screen.dimensions.width:screen.dimensions.height):0;
      const position=pending?.id===guide.id?pending.position:guide.position;
      line.hidden=position>limit;
      line.disabled=!canEditGuides()||!!pending;
      line.style[guide.axis==='x'?'left':'top']=position+'px';
      line.title=(guide.axis==='x'?translate("Вертикальная"):translate("Горизонтальная"))+translate(" направляющая: ")+position+translate(" (Delete — удалить)");
      line.setAttribute('aria-label',line.title);
    }
  }
  function movedGuide(guide:Guide,position:number):Guide{
    const screen=getScreen();return screen?{...guide,position:clampGuide(position,guide.axis==='x'?screen.dimensions.width:screen.dimensions.height)}:guide;
  }
  function paintDraggedGuide(current:NonNullable<typeof guideDrag>){
    current.line.style[current.guide.axis==='x'?'left':'top']=current.position+'px';
  }
  function updateDragPosition(current:NonNullable<typeof guideDrag>,event:PointerEvent){
    const coordinate=current.guide.axis==='x'?event.clientX:event.clientY;
    current.position=clampGuide(current.guide.position+(coordinate-current.start)/current.scale,current.limit);
  }
  function cancelGuideDrag(){
    const current=guideDrag;guideDrag=null;cancelAnimationFrame(guideFrame);guideFrame=0;
    if(current?.line.hasPointerCapture(current.pointer))current.line.releasePointerCapture(current.pointer);
  }
  function addGuide(axis:GuideAxis){const screen=getScreen();if(!screen||settings.guides.length>=128||!canEditGuides()||guideDrag||guideScope&&pendingGuides.has(guideScope))return;
    const position=(axis==='x'?screen.dimensions.width:screen.dimensions.height)/2;
    const id=crypto.randomUUID();submit('create',[{id,axis,position}],getRevision(),()=>queueMicrotask(()=>guideElements.get(id)?.focus({preventScroll:true})));
  }
  function guideFromEvent(event:Event){const id=event.target instanceof HTMLElement?event.target.closest<HTMLElement>('[data-guide-id]')?.dataset.guideId:undefined;return settings.guides.find(guide=>guide.id===id);}
  guideHost.addEventListener('pointerdown',event=>{
    const guide=guideFromEvent(event);const revision=getRevision();if(!guide||guideDrag||!event.isPrimary||event.button!==0||event.altKey||!guideScope||pendingGuides.has(guideScope)||!canEditGuides()||revision===null)return;
    event.preventDefault();event.stopPropagation();const line=guideElements.get(guide.id);if(!line)return;
    const screen=getScreen();if(!screen)return;
    line.focus({preventScroll:true});line.setPointerCapture(event.pointerId);
    guideDrag={guide,line,pointer:event.pointerId,start:guide.axis==='x'?event.clientX:event.clientY,position:guide.position,scope:guideScope,scale:viewport.scale,limit:guide.axis==='x'?screen.dimensions.width:screen.dimensions.height,revision};
  },{signal});
  guideHost.addEventListener('pointermove',event=>{
    const current=guideDrag;if(!current||current.pointer!==event.pointerId||current.scope!==guideScope)return;
    event.stopPropagation();
    if(current.scale!==viewport.scale){cancelGuideDrag();paintGuides();return;}
    updateDragPosition(current,event);
    if(!guideFrame)guideFrame=requestAnimationFrame(()=>{guideFrame=0;if(guideDrag===current)paintDraggedGuide(current);});
  },{signal});
  function finishGuide(event:PointerEvent,commit:boolean){
    const current=guideDrag;if(!current||current.pointer!==event.pointerId)return;
    event.stopPropagation();
    const valid=commit&&current.scope===guideScope&&current.scale===viewport.scale&&current.revision===getRevision()&&canEditGuides();
    if(valid)updateDragPosition(current,event);
    cancelGuideDrag();
    if(valid&&current.position!==current.guide.position){
      const guide={...current.guide,position:current.position};
      pendingGuides.set(current.scope,guide);
      paintDraggedGuide(current);
      submit('move',[guide],current.revision,undefined,()=>{
        if(pendingGuides.get(current.scope)!==guide)return;
        pendingGuides.delete(current.scope);
        if(!signal.aborted&&guideScope===current.scope)publishGuides(getScreen()?.guides??[]);
      });
    }else paintGuides();
  }
  guideHost.addEventListener('pointerup',event=>finishGuide(event,true),{signal});
  guideHost.addEventListener('pointercancel',event=>finishGuide(event,false),{signal});
  guideHost.addEventListener('lostpointercapture',event=>finishGuide(event,false),{signal});
  guideHost.addEventListener('keydown',event=>{
    const guide=guideFromEvent(event);if(!guide||!canEditGuides()||guideScope&&pendingGuides.has(guideScope))return;
    const delta=guide.axis==='x'?(event.key==='ArrowLeft'?-1:event.key==='ArrowRight'?1:0):(event.key==='ArrowUp'?-1:event.key==='ArrowDown'?1:0);
    if(guideDrag&&event.key!=='Escape'){event.preventDefault();event.stopPropagation();return;}
    if(event.key==='Delete'||event.key==='Backspace'){event.preventDefault();event.stopPropagation();submit('delete',[guide]);element('viewport').focus({preventScroll:true});}
    else if(event.key.startsWith('Arrow')){event.preventDefault();event.stopPropagation();if(delta){const moved=movedGuide(guide,guide.position+delta*(event.shiftKey?10:1));if(moved.position!==guide.position)submit('move',[moved]);}}
    else if(event.key==='Escape'&&guideDrag){event.preventDefault();event.stopPropagation();cancelGuideDrag();publishGuides(getScreen()?.guides??[]);}
  },{signal});

  function paintViewport() {
    const boundary = element('screen-boundary');
    boundary.style.transform = `translate(${viewport.x}px, ${viewport.y}px) scale(${viewport.scale})`;
    boundary.style.setProperty('--canvas-scale', String(viewport.scale));
    chrome.patch({zoomPercent:Math.round(viewport.scale * 100)});
    const grid = element('viewport');
    const spacing = settings.step * viewport.scale;
    grid.style.backgroundSize = `${spacing}px ${spacing}px`;
    grid.style.backgroundPosition = `${viewport.x}px ${viewport.y}px`;
    const overlay = element('canvas-grid-overlay');
    overlay.hidden = !getScreen();
    overlay.style.transform = boundary.style.transform;
    overlay.style.width = boundary.style.width;
    overlay.style.height = boundary.style.height;
    overlay.style.backgroundSize = `${settings.step}px ${settings.step}px`;
    overlay.dataset.gridVisible = String(settings.visible);
    overlay.style.setProperty('--canvas-scale',String(viewport.scale));
    paintGuides();
    onViewportChange();
  }

  function fitScreen(explicit?:{x:number;y:number;width:number;height:number}) {
    const screen = getScreen();
    if (!screen||guideDrag) return;
    const area = element('viewport'), focus=explicit??getFocusBounds(), { width, height } = focus??screen.dimensions;
    if (!area.clientWidth || !area.clientHeight) return;
    const scale = Math.min(width ? (area.clientWidth - 48) / width : 4, height ? (area.clientHeight - 48) / height : 4, 4);
    viewport.scale = Math.max(0.05, scale);
    viewport.x = (area.clientWidth - width * viewport.scale) / 2-(focus?.x??0)*viewport.scale;
    viewport.y = (area.clientHeight - height * viewport.scale) / 2-(focus?.y??0)*viewport.scale;
    paintViewport();
  }

  function renderCanvas() {
    const screen = getScreen();
    const boundary = element('screen-boundary');
    boundary.hidden = !screen;
    chrome.patch({available:!!screen,canEditGuides:!!screen&&canEditGuides()});
    const nextScope=scope(), revision=getRevision();
    if(nextScope!==guideScope||guideDrag&&(!canEditGuides()||guideDrag.revision!==revision)){cancelGuideDrag();guideScope=nextScope;}
    if(!guideDrag)publishGuides(screen?.guides??[]);
    if(nextScope&&screen&&revision!==null&&canEditGuides())migrateLegacy(nextScope,revision);
    if (!screen) {
      cancelAnimationFrame(fitFrame);
      resetTouches();
      displayedScreen = null;
      chrome.patch({caption:translate("Выберите экран, чтобы показать его на холсте.")});
      viewport = { scale: 1, x: 0, y: 0 }; paintViewport(); return;
    }
    const { width, height } = screen.dimensions;
    chrome.patch({caption:translate("Экран: {0} × {1} uiUnit",width,height)});
    boundary.style.width = `${width}px`; boundary.style.height = `${height}px`;
    if (displayedScreen !== screen.id) {
      resetTouches();
      displayedScreen = screen.id;
      scheduleFit();
    }
    paintViewport();
  }

  function zoomAt(scale: number, x: number, y: number) {
    if (!getSelectedScreen()||guideDrag) return;
    const next = Math.max(0.05, Math.min(4, scale));
    const factor = next / viewport.scale;
    viewport.x = x - (x - viewport.x) * factor;
    viewport.y = y - (y - viewport.y) * factor;
    viewport.scale = next; paintViewport();
  }
  function zoomCenter(scale: number) {
    const area = element('viewport'); zoomAt(scale, area.clientWidth / 2, area.clientHeight / 2);
  }
  const canvasArea = element('viewport');
  // Preserve zoom and canvas center when sidebars or the browser change size.
  let previousWidth = 0, previousHeight = 0;
  const observer = new ResizeObserver(entries => {
    const entry = entries[0];
    if (!entry) return;
    const { width, height } = entry.contentRect;
    if (width > 0 && height > 0) {
      if (previousWidth > 0 && previousHeight > 0 && displayedScreen) {
        if(guideDrag)cancelGuideDrag();
        viewport.x += (width - previousWidth) / 2;
        viewport.y += (height - previousHeight) / 2;
        paintViewport();
      }
      previousWidth = width;
      previousHeight = height;
    }
  });
  observer.observe(canvasArea);
  canvasArea.addEventListener('wheel', event => {
    if (!getSelectedScreen() || event.defaultPrevented || navigatingTouch) return;
    event.preventDefault();
    const rect = canvasArea.getBoundingClientRect();
    zoomAt(viewport.scale * Math.exp(-event.deltaY * 0.001), event.clientX - rect.left, event.clientY - rect.top);
  }, { passive: false, signal });
  canvasArea.addEventListener('keydown', event => {
    if (!getSelectedScreen() || event.defaultPrevented || guideDrag || navigatingTouch) return;
    const moves: Readonly<Partial<Record<string, readonly [number, number]>>> = { ArrowLeft: [30, 0], ArrowRight: [-30, 0], ArrowUp: [0, 30], ArrowDown: [0, -30] };
    const move = moves[event.key];
    if (!move) return;
    event.preventDefault(); viewport.x += move[0]; viewport.y += move[1]; paintViewport();
  }, { signal });
  const unmodifiedPrimary = (event: PointerEvent) =>
    event.button === 0 && !event.altKey && !event.shiftKey && !event.ctrlKey && !event.metaKey;
  let drag: { id: number; x: number; y: number; clickScope: string | null } | null = null;
  const touches = new Map<number, Point>();
  let navigatingTouch = false;
  let pinch: { distance: number; scale: number; anchor: Point } | null = null;
  function touchGeometry() {
    if (touches.size !== 2) return null;
    const [a,b]=[...touches.values()];
    if(!a||!b)return null;
    const rect=canvasArea.getBoundingClientRect();
    return { distance: Math.hypot(a.x-b.x,a.y-b.y), x:(a.x+b.x)/2-rect.left, y:(a.y+b.y)/2-rect.top };
  }
  function beginPinch() {
    const pair=touchGeometry();
    pinch=pair&&pair.distance>0?{distance:pair.distance,scale:viewport.scale,
      anchor:{x:(pair.x-viewport.x)/viewport.scale,y:(pair.y-viewport.y)/viewport.scale}}:null;
  }
  function consumeTouch(event:PointerEvent) { event.preventDefault();event.stopImmediatePropagation(); }
  // Capture before the node/guide editors: a second finger turns an uncommitted
  // single-pointer edit into navigation, never into a document mutation.
  canvasArea.addEventListener('pointerdown',event=>{
    if(event.pointerType!=='touch'||!getSelectedScreen())return;
    touches.set(event.pointerId,{x:event.clientX,y:event.clientY});
    if(touches.size<2&&!navigatingTouch)return;
    consumeTouch(event);
    if(!navigatingTouch){
      navigatingTouch=true;
      cancelAnimationFrame(fitFrame);
      drag=null;
      cancelGuideDrag();paintGuides();
      cancelNodeGesture();
      setPresenceCursor(null,null);
    }
    for(const id of touches.keys())if(!canvasArea.hasPointerCapture(id))canvasArea.setPointerCapture(id);
    beginPinch();
  },{capture:true,signal});
  canvasArea.addEventListener('pointermove',event=>{
    if(event.pointerType!=='touch'||!touches.has(event.pointerId))return;
    touches.set(event.pointerId,{x:event.clientX,y:event.clientY});
    if(!navigatingTouch)return;
    consumeTouch(event);
    const pair=touchGeometry();
    if(!pair)return;
    if(!pinch){beginPinch();return;}
    viewport.scale=Math.max(0.05,Math.min(4,pinch.scale*pair.distance/pinch.distance));
    viewport.x=pair.x-pinch.anchor.x*viewport.scale;
    viewport.y=pair.y-pinch.anchor.y*viewport.scale;
    paintViewport();
  },{capture:true,signal});
  function endTouch(event:PointerEvent){
    if(event.pointerType!=='touch'||!touches.delete(event.pointerId)||!navigatingTouch)return;
    consumeTouch(event);
    // The remaining finger must not resume a drag or invoke the background action.
    if(!touches.size)navigatingTouch=false;
    beginPinch();
  }
  for(const name of ['pointerup','pointercancel'] as const){
    canvasArea.addEventListener(name,endTouch,{capture:true,signal});
    window.addEventListener(name,event=>{
      if(!(event.target instanceof Node)||!canvasArea.contains(event.target))endTouch(event);
    },{capture:true,signal});
  }
  canvasArea.addEventListener('lostpointercapture',event=>{
    if(navigatingTouch&&event.target===canvasArea&&!canvasArea.hasPointerCapture(event.pointerId))endTouch(event);
  },{capture:true,signal});
  function resetTouches(){
    const ids=[...touches.keys()];touches.clear();navigatingTouch=false;pinch=null;
    for(const id of ids)if(canvasArea.hasPointerCapture(id))canvasArea.releasePointerCapture(id);
  }
  canvasArea.addEventListener('pointerdown', event => {
    if (guideDrag || !getSelectedScreen() || event.defaultPrevented || !event.isPrimary || (event.button !== 0 && event.button !== 1)) return;
    if (event.button === 0 && !event.altKey && event.target instanceof Element && event.target.closest('[data-visual-node]')) return;
    event.preventDefault();
    canvasArea.focus({ preventScroll: true });
    const background = event.target instanceof Element &&
      !event.target.closest('[data-visual-node],[data-guide-id],[data-resize-handle],[data-grid-axis],[data-splitter]');
    drag = { id: event.pointerId, x: event.clientX, y: event.clientY,
      clickScope: background && unmodifiedPrimary(event) ? scope() : null };
    canvasArea.setPointerCapture(event.pointerId);
  }, { signal });
  canvasArea.addEventListener('pointermove', event => {
    if (getSelectedScreen()) { const rect = canvasArea.getBoundingClientRect(); const x = (event.clientX - rect.left - viewport.x) / viewport.scale, y = (event.clientY - rect.top - viewport.y) / viewport.scale; setPresenceCursor(Math.abs(x) <= 10000000 && Math.abs(y) <= 10000000 ? { x, y } : null, getSelectedScreen()); }
    if (!drag || event.pointerId !== drag.id) return;
    const dx = event.clientX - drag.x, dy = event.clientY - drag.y;
    if (dx || dy) drag.clickScope = null;
    viewport.x += dx; viewport.y += dy;
    drag.x = event.clientX; drag.y = event.clientY; paintViewport();
  }, { signal });
  canvasArea.addEventListener('pointerleave', () => { setPresenceCursor(null, null); }, { signal });
  function endDrag(event: PointerEvent) { if (drag?.id === event.pointerId) drag = null; }
  canvasArea.addEventListener('pointerup', event => {
    if (drag?.id !== event.pointerId) return;
    const { clickScope, x, y } = drag;
    endDrag(event);
    if (clickScope && clickScope === scope() && unmodifiedPrimary(event) && x === event.clientX && y === event.clientY)
      onBackgroundClick();
  }, { signal });
  canvasArea.addEventListener('pointercancel', endDrag, { signal });
  canvasArea.addEventListener('lostpointercapture', endDrag, { signal });


  function scheduleFit() {
    cancelAnimationFrame(fitFrame);
    fitFrame = requestAnimationFrame(()=>fitScreen());
  }
  function resetDocument() {
    cancelAnimationFrame(fitFrame);
    const pointer = drag?.id;
    drag = null;
    if (pointer !== undefined && canvasArea.hasPointerCapture(pointer)) canvasArea.releasePointerCapture(pointer);
    cancelGuideDrag();
    resetTouches();
    pendingGuides.clear();
    attemptedMigration.clear();
  }
  return {
    render: renderCanvas,
    fit: ()=>fitScreen(),
    focusBounds(bounds:{x:number;y:number;width:number;height:number}){cancelAnimationFrame(fitFrame);fitScreen(bounds);},
    capture:()=>({...viewport}),
    restore(next:{scale:number;x:number;y:number}){cancelAnimationFrame(fitFrame);viewport={...next};paintViewport();},
    scheduleFit,
    resetDocument,
    zoomIn:()=>zoomCenter(viewport.scale*1.25),zoomOut:()=>zoomCenter(viewport.scale/1.25),actualSize:()=>zoomCenter(1),
    get scale() { return viewport.scale; },
    get grid() { return settings; },
    addGuide,
    setGrid(next: Partial<GridSettings>) {
      if (next.step !== undefined && !validGridStep(next.step)) return;
      if(next.guidesVisible===false&&guideDrag)cancelGuideDrag();
      settings = {...settings, ...next, guides:settings.guides};
      chrome.patch({grid:settings});
      paintViewport();
    },
    toViewportPoint: (point: Point): Point => ({ x: viewport.x + point.x * viewport.scale, y: viewport.y + point.y * viewport.scale }),
    dispose() { lifetime.abort(); observer.disconnect(); resetDocument();for(const line of guideElements.values())line.remove();guideElements.clear(); }
  };
}
