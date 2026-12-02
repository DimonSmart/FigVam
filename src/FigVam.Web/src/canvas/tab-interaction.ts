import type { TabHeader } from './canvas-model';
type Interaction = {header:TabHeader; design?:boolean; select?: (control:string,tab:string)=>void; state?: (id:string,state:number)=>void};
const bindings = new WeakMap<HTMLElement,Interaction>();
const installed = new WeakSet<HTMLElement>();
export function tabInteraction(node:HTMLElement){return bindings.get(node);}
export function bindTab(node:HTMLElement, interaction:Interaction|undefined){
  if(!interaction){bindings.delete(node);return;}
  bindings.set(node,interaction);
  if(installed.has(node))return;
  installed.add(node);
  let hover=false,pressed=false,focused=false;
  const report=()=>{const b=bindings.get(node);if(b?.header.enabled)b.state?.(node.dataset.visualNode??'',(hover?1:0)|(pressed?2:0)|(focused?4:0));};
  const select=()=>{const b=bindings.get(node);if(b&&(b.header.enabled||b.design)&&!b.header.selected)b.select?.(b.header.controlId,b.header.tabId);};
  node.addEventListener('pointerenter',()=>{hover=true;report();});
  node.addEventListener('pointerleave',()=>{hover=false;pressed=false;report();});
  node.addEventListener('pointerdown',e=>{e.stopPropagation();if(e.button===0){pressed=true;report();}});
  node.addEventListener('pointerup',()=>{pressed=false;report();});
  node.addEventListener('pointercancel',()=>{pressed=false;report();});
  node.addEventListener('focus',()=>{focused=true;report();});
  node.addEventListener('blur',()=>{focused=false;report();});
  node.addEventListener('click',e=>{e.stopPropagation();select();});
  node.addEventListener('keydown',e=>{
    const b=bindings.get(node);if(!b||(!b.header.enabled&&!b.design))return;
    const h=b.header;
    if(e.key==='Enter'||e.key===' '){e.preventDefault();e.stopPropagation();select();return;}
    const direction=e.key===(h.vertical?'ArrowDown':'ArrowRight')?1:e.key===(h.vertical?'ArrowUp':'ArrowLeft')?-1:0;
    if(!direction&&e.key!=='Home'&&e.key!=='End')return;
    e.preventDefault();e.stopPropagation();
    const siblings=[...node.parentElement?.querySelectorAll<HTMLElement>(':scope > [role="tab"]')??[]].filter(n=>b.design||n.getAttribute('aria-disabled')!=='true');
    const i=siblings.indexOf(node);
    const target=siblings[e.key==='Home'?0:e.key==='End'?siblings.length-1:(i+direction+siblings.length)%siblings.length];
    if(target){target.focus();target.click();}
  });
}
