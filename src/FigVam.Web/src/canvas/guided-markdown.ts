import { t as translate } from "../i18n/language";
import { guidedAlias, type GuidedBinding, type GuidedMarkdown, type GuidedScenario } from './guided-preview';

export function suggestedGuidedAlias(label:string, bindings:Record<string,GuidedBinding>, binding:GuidedBinding){
  const current=Object.entries(bindings).find(([,existing])=>existing.screenId===binding.screenId&&existing.nodeId===binding.nodeId&&existing.targetOccurrenceId===binding.targetOccurrenceId);
  if(current)return current[0];
  const slug=label.toLowerCase().replace(/[^a-z0-9_-]+/g,'-').replace(/^[^a-z]+|[-_]+$/g,'').slice(0,55);
  const base=guidedAlias.test(slug)?slug:binding.nodeId?'element':'screen';
  let alias=base, counter=2;
  while(Object.hasOwn(bindings,alias))alias=base+'-'+counter++;
  return alias;
}

// Markdown is another view of the same stable IDs. Preserve aliases already used
// by the author; generate readable aliases for newly picked objects.
export function writeGuidedMarkdown(scenario:GuidedScenario,names:ReadonlyMap<string,string>):GuidedMarkdown{
  const bindings={...scenario.markdown?.bindings};
  const active=new Map<string,GuidedBinding>();
  function ref(screenId:string,nodeId?:string,actionNodeId?:string){
    const pinned=Object.values(bindings).find(b=>b.screenId===screenId&&b.nodeId===nodeId&&b.targetOccurrenceId===actionNodeId);
    const binding:GuidedBinding={screenId,...(nodeId?{nodeId}:{}),...(pinned?.targetOccurrenceId?{targetOccurrenceId:pinned.targetOccurrenceId}:{})};
    const alias=suggestedGuidedAlias(names.get(nodeId??screenId)||'',bindings,binding);
    bindings[alias]=binding;active.set(alias,binding);
    return '@'+alias;
  }
  const seconds=(ms:number)=>String(ms/1000)+'s';
  let screen=scenario.startScreenId;
  const sections=scenario.steps.map(step=>{
    const commands:string[]=[];
    const captionIsPlain=step.text!==''&&!step.text.split('\n').some(line=>/^(?:# |## |\x60\x60\x60)/.test(line.trim())||line!==line.trim());
    if(step.action!=='require'&&step.screenId!==screen)commands.push('scope '+ref(step.screenId));
    if(!captionIsPlain&&step.text!==(step.heading??'')&&(step.action!=='require'||step.text))commands.push('caption '+JSON.stringify(step.text));
    if(step.action==='require')commands.push('require screen '+ref(step.screenId));
    if(step.action==='banner')commands.push('banner '+seconds(step.durationMs??2400));
    if(step.highlight)commands.push('highlight '+ref(step.screenId,step.highlight.nodeId)+' '+seconds(step.highlight.ms));
    if(step.nodeId){
      const target=ref(step.screenId,step.nodeId,step.actionNodeId);
      commands.push(step.action==='input'?'fill '+target+' '+JSON.stringify(step.value):step.action==='click'?'click '+target:'point '+target);
    }
    if(step.expect?.screenId)commands.push('expect screen '+ref(step.expect.screenId));
    if(step.expect?.variable)commands.push('expect variable '+step.expect.variable.id+' '+JSON.stringify(step.expect.variable.value));
    screen=step.expect?.screenId??step.screenId;
    return ['## '+(step.heading??'—'),...(captionIsPlain?[step.text]:[]),
      ...(commands.length?['\x60\x60\x60figvam',...commands,'\x60\x60\x60']:[])].join('\n');
  });
  return {text:['# '+(scenario.name.trim()||translate("Новый сценарий")),...sections].join('\n\n')+'\n',bindings:Object.fromEntries(active)};
}
