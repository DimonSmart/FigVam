import type { LayoutBox } from './canvas-model';

export function splitRatioAfterDelta(box: LayoutBox, delta: number): number | null {
  const {splitActualRatio: initial, splitAvailableLength: length, splitMinimumRatio: min, splitMaximumRatio: max} = box;
  if (initial === undefined || length === undefined || length <= 0 ||
      min === undefined || max === undefined || !Number.isFinite(delta)) return null;
  return Math.max(min, Math.min(max, initial + delta / length));
}

interface PreviewSplitter {
  box: LayoutBox;
  horizontal: boolean;
  savedRatio: number;
  change(ratio: number): void;
  commit?(ratio: number): void;
}
const interactions = new WeakMap<HTMLElement, PreviewSplitter | undefined>();
const listeners = new WeakSet<HTMLElement>();

// Geometry is server-authored. The gesture supplies only a proposed ratio.
export function bindPreviewSplitter(handle: HTMLElement, interaction: PreviewSplitter | undefined) {
  interactions.set(handle, interaction);
  if (listeners.has(handle) || !interaction) return;
  listeners.add(handle);
  let drag: {pointer:number; x:number; y:number; matrix:DOMMatrixReadOnly; interaction:PreviewSplitter; moved:boolean; last:number|null} | null = null;
  function localMatrix() {
    let matrix = new DOMMatrixReadOnly();
    for (let element:HTMLElement|null = handle.parentElement; element; element = element.parentElement) {
      const transform = getComputedStyle(element).transform;
      if (transform !== 'none') matrix = new DOMMatrixReadOnly(transform).multiply(matrix);
    }
    return matrix.inverse();
  }
  handle.addEventListener('pointerdown', event => {
    const current = interactions.get(handle);
    if (!current || !event.isPrimary || event.button !== 0 || !current.box.splitAvailableLength) return;
    event.preventDefault();
    event.stopPropagation();
    handle.focus({preventScroll:true});
    drag = {pointer:event.pointerId,x:event.clientX,y:event.clientY,matrix:localMatrix(),interaction:current,moved:false,last:null};
    handle.setPointerCapture(event.pointerId);
  });
  function move(event:PointerEvent) {
    if (!drag || drag.pointer !== event.pointerId) return;
    const origin = drag.matrix.transformPoint(new DOMPoint(0,0));
    const delta = drag.matrix.transformPoint(new DOMPoint(event.clientX-drag.x,event.clientY-drag.y));
    const displacement = drag.interaction.horizontal ? delta.x-origin.x : delta.y-origin.y;
    if (!drag.moved && Math.abs(displacement) < 1) return;
    drag.moved = true;
    const ratio = splitRatioAfterDelta(drag.interaction.box, displacement);
    if (ratio !== null && ratio !== drag.last) {
      if(drag.last===null&&ratio===drag.interaction.box.splitActualRatio)return;
      drag.last = ratio;
      drag.interaction.change(ratio===drag.interaction.box.splitActualRatio?drag.interaction.savedRatio:ratio);
    }
  }
  handle.addEventListener('pointermove', move);
  handle.addEventListener('pointerup', event => {
    if (drag?.pointer !== event.pointerId) return;
    move(event);
    const completed=drag;
    drag = null;
    if(completed&&completed.last!==null)completed.interaction.commit?.(completed.last===completed.interaction.box.splitActualRatio?completed.interaction.savedRatio:completed.last);
    if (handle.hasPointerCapture(event.pointerId)) handle.releasePointerCapture(event.pointerId);
  });
  function cancel(event:PointerEvent) {
    if (drag?.pointer !== event.pointerId) return;
    const old = drag;
    drag = null;
    if (old.last!==null) old.interaction.change(old.interaction.savedRatio);
  }
  handle.addEventListener('pointercancel', cancel);
  handle.addEventListener('lostpointercapture', cancel);
  handle.addEventListener('keydown', event => {
    const current = interactions.get(handle);
    if (!current) return;
    const negative = current.horizontal ? 'ArrowLeft' : 'ArrowUp';
    const positive = current.horizontal ? 'ArrowRight' : 'ArrowDown';
    if (event.key !== negative && event.key !== positive && event.key !== 'Home' && event.key !== 'End') return;
    event.preventDefault();event.stopPropagation();
    const length = current.box.splitAvailableLength ?? 0;
    const ratio = splitRatioAfterDelta(current.box, event.key === 'Home' ? -length :
      event.key === 'End' ? length : event.key === negative ? -10 : 10);
    if (ratio !== null) {current.change(ratio);current.commit?.(ratio);}
  });
}

export function previewSplitterInteraction(handle: HTMLElement) {
  return interactions.get(handle);
}
