import type { NumericPart } from './canvas-model';

export interface NumericInteraction {
  part:NumericPart;read():number;change(value:number):void;draft(value:string|undefined):void;
  state(flags:number):void;trigger(event:number,role?:string,value?:number):void;
}
const bindings=new WeakMap<HTMLElement,NumericInteraction>();
const installed=new WeakSet<HTMLElement>();
export function numericPartInteraction(node:HTMLElement){return bindings.get(node);}
export function validNumeric(value:number,p:Pick<NumericPart,'minimum'|'maximum'|'step'>){
  const q=(value-p.minimum)/p.step;
  return Number.isFinite(value)&&value>=p.minimum&&value<=p.maximum&&p.step>0&&Math.abs(q-Math.round(q))<=1e-9*Math.max(1,Math.abs(q));
}
export function nextNumeric(value:number,p:NumericPart,direction:1|-1):number|null{
  let q=(value-p.minimum)/p.step;
  if(Math.abs(q-Math.round(q))<=1e-9*Math.max(1,Math.abs(q)))q=Math.round(q);
  let next=p.minimum+(direction>0?Math.floor(q)+1:Math.ceil(q)-1)*p.step;
  if(next>p.maximum&&next-p.maximum<=1e-12*p.step)next=p.maximum;
  if(next<p.minimum&&p.minimum-next<=1e-12*p.step)next=p.minimum;
  return validNumeric(next,p)&&(direction>0?next>value:next<value)?next:null;
}
export function bindNumericPart(node:HTMLElement,interaction:NumericInteraction|undefined){
  if(!interaction){bindings.delete(node);return;}
  bindings.set(node,interaction);
  if(installed.has(node))return;
  installed.add(node);
  let hover=false,pressed=false,focused=false,edited=false;
  let committed=interaction.read();
  const invalid=()=>{const b=bindings.get(node);return !!b&&node instanceof HTMLInputElement&&!validNumeric(node.valueAsNumber,b.part);};
  const report=()=>bindings.get(node)?.state((hover?1:0)|(pressed?2:0)|(focused?4:0)|(invalid()?32:0));
  const step=(direction:1|-1)=>{
    const b=bindings.get(node);if(!b?.part.enabled)return;
    if(direction>0?!b.part.canIncrement:!b.part.canDecrement)return;
    edited=false;b.draft(undefined);
    // Keyboard and pointer activation use the same semantic step. The server
    // determines the next value; this adapter does not predict it.
    b.trigger(0,direction>0?'Increment':'Decrement');
    report();
  };
  node.addEventListener('pointerenter',()=>{hover=true;report();});
  node.addEventListener('pointerleave',()=>{hover=false;pressed=false;report();});
  node.addEventListener('pointerdown',e=>{if(e.button===0){pressed=true;report();}e.stopPropagation();});
  node.addEventListener('pointerup',()=>{pressed=false;report();});
  node.addEventListener('pointercancel',()=>{pressed=false;report();});
  node.addEventListener('focus',()=>{focused=true;if(!edited)committed=bindings.get(node)?.read()??committed;report();});
  node.addEventListener('blur',()=>{focused=false;report();});
  if(node instanceof HTMLInputElement){
    node.addEventListener('input',()=>{
      const b=bindings.get(node);if(!b?.part.enabled)return;
      const n=node.valueAsNumber;
      const bad=invalid();b.draft(node.value);node.setAttribute('aria-invalid',String(bad));
      if(!bad){edited=n!==committed;if(n!==b.read())b.change(n);}
      report();
    });
    node.addEventListener('change',()=>{const b=bindings.get(node);if(b?.part.enabled&&!invalid()&&edited){edited=false;committed=node.valueAsNumber;b.trigger(1,'ValueEditor',node.valueAsNumber);}});
    node.addEventListener('keydown',e=>{
      const b=bindings.get(node);if(!b?.part.enabled||e.isComposing)return;
      if(e.key==='ArrowUp'||e.key==='ArrowDown'){e.preventDefault();e.stopPropagation();step(e.key==='ArrowUp'?1:-1);}
      else if(e.key==='Enter'&&validNumeric(node.valueAsNumber,b.part)){e.preventDefault();e.stopPropagation();b.trigger(4,'ValueEditor',node.valueAsNumber);}
    });
  }else{
    const activate=()=>{const b=bindings.get(node);if(b)step(b.part.role==='Increment'?1:-1);};
    node.addEventListener('click',e=>{e.stopPropagation();activate();});
    node.addEventListener('keydown',e=>{if(e.key==='Enter'||e.key===' '){e.preventDefault();e.stopPropagation();activate();}});
  }
}
