export type GuideAxis = 'x' | 'y';
export interface Guide { id: string; axis: GuideAxis; position: number }
export interface GridSettings { visible: boolean; step: number; snap: boolean; snapObjects: boolean; snapGuides?: boolean; guidesVisible?: boolean; guides: readonly Guide[] }
export const defaultGridSettings: GridSettings = { visible: false, step: 20, snap: false, snapObjects: false, snapGuides:true, guidesVisible:true, guides: [] };
export function clampGuide(position:number, limit:number) { return Math.max(0,Math.min(limit,Math.round(position*1000)/1000)); }
export function decodeGuides(value:unknown): Guide[] {
  if(!Array.isArray(value))return [];
  return value.flatMap<Guide>((item:unknown)=>{
    if(typeof item!=='object'||item===null||!('id' in item)||typeof item.id!=='string'||!('axis' in item)||(item.axis!=='x'&&item.axis!=='y')||!('position' in item)||typeof item.position!=='number'||!Number.isFinite(item.position)||item.position<0)return [];
    return [{id:item.id,axis:item.axis,position:item.position}];
  }).filter((guide,index,all)=>all.findIndex(item=>item.id===guide.id)===index).slice(0,128);
}
export function validGridStep(step: number): boolean {
  return Number.isInteger(step) && step >= 2 && step <= 500;
}
export interface Snap { delta: number; guide: number }
export function closestSnap(anchors: readonly number[], targets: readonly number[], gridStep: number | null, tolerance: number): Snap | null {
  let best: Snap | null = null;
  for (const anchor of anchors) {
    const candidates = gridStep === null ? targets : [...targets, Math.round(anchor / gridStep) * gridStep];
    for (const guide of candidates) {
      const delta = guide - anchor;
      if (Math.abs(delta) <= tolerance && (!best || Math.abs(delta) < Math.abs(best.delta))) best = { delta, guide };
    }
  }
  return best;
}
/** Prefer manual guides over object anchors over the grid, regardless of distance. */
export function prioritizedSnap(anchors: readonly number[], manual: readonly number[], objects: readonly number[], step: number | null, tolerance: number): (Snap & { priority: number }) | null {
  const manualSnap=closestSnap(anchors,manual,null,tolerance);
  if(manualSnap)return {...manualSnap,priority:0};
  const objectSnap=closestSnap(anchors,objects,null,tolerance);
  if(objectSnap)return {...objectSnap,priority:1};
  const gridSnap=closestSnap(anchors,[],step,tolerance);
  return gridSnap?{...gridSnap,priority:2}:null;
}
interface Range { min: number; max: number }
export function proportionalSize(width: number, height: number, dx: number, dy: number, horizontal: Range, vertical: Range): [number, number] | null {
  if (!(width > 0 && height > 0)) return null;
  const min = Math.max(horizontal.min / width, vertical.min / height);
  const max = Math.min(horizontal.max / width, vertical.max / height);
  if (min > max) return null;
  const change = Math.abs(dx / width) >= Math.abs(dy / height) ? dx / width : dy / height;
  const factor = Math.max(min, Math.min(max, 1 + change));
  return [width * factor, height * factor];
}

export function selectionRoots(model:{nodes:ReadonlyMap<string,{parentId:string}>},ids:readonly string[]):string[]{
  const selected=new Set(ids);
  return [...selected].filter(id=>{let parent=model.nodes.get(id)?.parentId;const visited=new Set<string>();while(parent&&!visited.has(parent)){if(selected.has(parent))return false;visited.add(parent);parent=model.nodes.get(parent)?.parentId;}return true;});
}

export function inheritedLock(model:{nodes:ReadonlyMap<string,{parentId:string;designOccurrence?:unknown;designComponentOwnerId?:string;properties:Record<string,{type:string;value?:unknown}|undefined>}>},id:string):boolean {
  const initial=model.nodes.get(id);
  if(initial?.designComponentOwnerId&&initial.designComponentOwnerId!==id)return true;
  const visited=new Set<string>();
  for(let key=id,node=model.nodes.get(key);node&&!visited.has(key);key=node.parentId,node=model.nodes.get(key)){
    visited.add(key);
    if(node.designOccurrence)return true;
    // Slot content remains authored even though its visual parent is virtual.
    if((!node.designComponentOwnerId||node.designComponentOwnerId===key)&&node.properties.editorLocked?.type==='boolean'&&node.properties.editorLocked.value===true)return true;
  }
  return false;
}
