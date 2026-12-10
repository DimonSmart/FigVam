import type { RenderModel } from './screen-renderer';
import { requiredRecord, text } from '../api/decode';

export interface SurfacePresentation {
  instanceId: string | null;
  screenId: string;
  bounds: {x:number;y:number;width:number;height:number};
  interactive: boolean;
  modal: boolean;
  backdropColor: string | null;
}
export function readSurfacePresentation(value: unknown): SurfacePresentation {
  const item = requiredRecord(value), bounds = requiredRecord(item.bounds);
  const x = Number(bounds.x), y = Number(bounds.y), width = Number(bounds.width), height = Number(bounds.height);
  if (![x,y,width,height].every(Number.isFinite) || width < 0 || height < 0) throw new Error('Invalid overlay geometry');
  return { instanceId:item.instanceId==null?null:text(item.instanceId), screenId:text(item.screenId),
    bounds:{x,y,width,height}, interactive:item.interactive===true, modal:item.modal===true,
    backdropColor:item.backdropColor==null?null:text(item.backdropColor) };
}

// Preview and screenshot use the same server-calculated stacking and dimensions.
export function previewSurface(model: Pick<RenderModel, 'screen' | 'boxes'>, root: DocumentFragment, interactive: boolean,
  presentation?: SurfacePresentation): HTMLElement {
  const bounds = presentation?.bounds ?? model.boxes.get(model.screen)?.bounds;
  if (!bounds) throw new Error('Missing preview geometry');
  const surface = document.createElement('div');
  surface.className = 'preview-screen';
  surface.dataset.previewScreen = model.screen;
  surface.dataset.previewInstance = presentation?.instanceId ?? '';
  surface.dataset.overlayModal = presentation?.modal ? 'true' : 'false';
  if(presentation?.modal){
    surface.setAttribute('role','dialog');
    surface.setAttribute('aria-modal','true');
    surface.setAttribute('aria-label','Preview dialog');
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
