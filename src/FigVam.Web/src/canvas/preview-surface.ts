import { t as translate } from "../i18n/language";
import type { RenderModel } from './screen-renderer';
import { requiredRecord, text } from '../api/decode';

export interface SurfacePresentation {
  instanceId: string | null;
  screenId: string;
  bounds: {x:number;y:number;width:number;height:number};
  interactive: boolean;
  modal: boolean;
  backdropColor: string | null;
  contentSource: 'Screen' | 'ControlTemplatePart';
  ownerNodeId: string | null;
  popupRole: string | null;
  dynamicRole: string | null;
  contentRootNodeId: string | null;
  dynamicParts: { id: string; key: string; value: string; label: string; enabled: boolean; selected: boolean; active: boolean; state: string | null }[];
  secondaryDynamicRole: string | null;
  secondaryDynamicParts: { id: string; key: string; value: string; label: string; enabled: boolean; selected: boolean; active: boolean; state: string | null }[];
}
export function readSurfacePresentation(value: unknown): SurfacePresentation {
  const item = requiredRecord(value), bounds = requiredRecord(item.bounds);
  const x = Number(bounds.x), y = Number(bounds.y), width = Number(bounds.width), height = Number(bounds.height);
  if (![x,y,width,height].every(Number.isFinite) || width < 0 || height < 0) throw new Error('Invalid overlay geometry');
  return { instanceId:item.instanceId==null?null:text(item.instanceId), screenId:text(item.screenId),
    bounds:{x,y,width,height}, interactive:item.interactive===true, modal:item.modal===true,
    backdropColor:item.backdropColor==null?null:text(item.backdropColor),
    contentSource:item.contentSource==='ControlTemplatePart'?'ControlTemplatePart':'Screen',
    ownerNodeId:item.ownerNodeId==null?null:text(item.ownerNodeId),
    popupRole:item.popupRole==null?null:text(item.popupRole),
    dynamicRole:item.dynamicRole==null?null:text(item.dynamicRole),
    contentRootNodeId:item.contentRootNodeId==null?null:text(item.contentRootNodeId),
    dynamicParts:Array.isArray(item.dynamicParts)?item.dynamicParts.map(raw=>{const part=requiredRecord(raw);return{
      id:text(part.id),key:text(part.key),value:text(part.value),label:text(part.label),
      enabled:part.enabled===true,selected:part.selected===true,active:part.active===true,
      state:part.state==null?null:text(part.state)};}):[],
    secondaryDynamicRole:item.secondaryDynamicRole==null?null:text(item.secondaryDynamicRole),
    secondaryDynamicParts:Array.isArray(item.secondaryDynamicParts)?item.secondaryDynamicParts.map(raw=>{const part=requiredRecord(raw);return{
      id:text(part.id),key:text(part.key),value:text(part.value),label:text(part.label),
      enabled:part.enabled===true,selected:part.selected===true,active:part.active===true,
      state:part.state==null?null:text(part.state)};}):[] };
}

// Preview and screenshot use the same server-calculated stacking and dimensions.
export function previewSurface(model: Pick<RenderModel, 'screen' | 'boxes' | 'theme'>, root: DocumentFragment, interactive: boolean,
  presentation?: SurfacePresentation): HTMLElement {
  const bounds = presentation?.bounds ?? model.boxes.get(model.screen)?.bounds;
  if (!bounds) throw new Error('Missing preview geometry');
  const surface = document.createElement('div');
  surface.className = 'preview-screen';
  surface.dataset.previewScreen = model.screen;
  surface.dataset.previewInstance = presentation?.instanceId ?? '';
  surface.dataset.overlayModal = presentation?.modal ? 'true' : 'false';
  surface.dataset.contentSource = presentation?.contentSource ?? 'Screen';
  // Each surface paints atomically in overlay-stack order. A sticky or
  // otherwise elevated descendant may not escape into the next surface.
  surface.style.isolation = 'isolate';
  // Screens have no authored surface background property. Modal screens
  // therefore use an opaque theme background; non-modal authored surfaces
  // and custom template popups retain their own transparency.
  if (presentation?.modal) surface.style.backgroundColor = model.theme === 'Dark' ? '#232832' : '#ffffff';
  if(presentation?.ownerNodeId)surface.dataset.ownerNodeId=presentation.ownerNodeId;
  if(presentation?.contentRootNodeId)surface.dataset.contentRootNodeId=presentation.contentRootNodeId;
  if(presentation?.modal){
    surface.setAttribute('role','dialog');
    surface.setAttribute('aria-modal','true');
    surface.setAttribute('aria-label',translate("Preview dialog"));
    surface.tabIndex=-1;
  }
  surface.style.width = `${bounds.width}px`;
  surface.style.height = `${bounds.height}px`;
  if(presentation){
    surface.style.left=`${bounds.x}px`;
    surface.style.top=`${bounds.y}px`;
    if(presentation.backdropColor)surface.style.boxShadow=`0 0 0 100vmax ${presentation.backdropColor}`;
  }
  surface.inert = !interactive;
  if(!interactive) surface.style.pointerEvents='none';
  surface.append(root);
  return surface;
}
