import type { ELK, ElkNode, ElkExtendedEdge } from 'elkjs/lib/elk-api';
import { t } from '../../i18n/language';
import type { GraphEdge, TransitionGraph } from './transition-graph-model';

export const graphPresets={
  screens:{previewWidth:216,previewHeight:220,labelWidth:144,spacing:40},
  balanced:{previewWidth:170,previewHeight:176,labelWidth:168,spacing:46},
  transitions:{previewWidth:108,previewHeight:112,labelWidth:210,spacing:54},
} as const;
export type GraphPreset=keyof typeof graphPresets;
export const graphFont='12px system-ui, sans-serif';
export const graphLineHeight=16;
export function wrapGraphText(text:string,width:number,measure:(value:string)=>number,maxLines=5):string[]{
  const words=text.trim().split(/\s+/),lines:string[]=[];
  let line='';
  for(const word of words){
    if(line&&measure(line+' '+word)<=width){line+=' '+word;continue;}
    if(line){lines.push(line);line='';}
    for(const char of word){
      if(line&&measure(line+char)>width){lines.push(line);line='';}
      line+=char;
    }
  }
  if(line)lines.push(line);
  if(lines.length>maxLines){
    let last=lines[maxLines-1]!;
    while(last&&measure(last+'…')>width)last=last.slice(0,-1);
    return [...lines.slice(0,maxLines-1),last+'…'];
  }
  return lines;
}
export function graphEdgeText(edge:GraphEdge):string{
  const first=edge.actions[0]!;
  return [edge.kind==='openOverlay'?t('Overlay')+':':'',first.trigger+' · '+first.event,first.condition,
    edge.actions.length>1?t('+{0} more transitions',edge.actions.length-1):''].filter(Boolean).join(' ');
}
export interface GraphLayout {
  width:number;height:number;
  nodes:{id:string;x:number;y:number;width:number;height:number;previewWidth:number;previewHeight:number;title:string[]}[];
  edges:{id:string;paths:string[];label:{x:number;y:number;width:number;height:number;lines:string[]}}[];
}
let layoutEngine:Promise<ELK>|undefined;
export async function layoutTransitionGraph(graph:TransitionGraph,preset:GraphPreset,measure:(value:string)=>number,entryId?:string):Promise<GraphLayout>{
  const style=graphPresets[preset],padding=10;
  const nodes=graph.nodes.map(({screen})=>{
    const pw=style.previewWidth, ph=style.previewHeight;
    const scale=Math.min(pw/Math.max(1,screen.dimensions.width),ph/Math.max(1,screen.dimensions.height));
    const previewWidth=Math.max(1,screen.dimensions.width*scale),previewHeight=Math.max(1,screen.dimensions.height*scale);
    const width=pw+padding*2, title=wrapGraphText((screen.id===entryId?'▶ ':'')+(screen.name||screen.label),width-padding*2,measure,3);
    return {id:screen.id,width,height:padding*2+previewHeight+title.length*graphLineHeight+24,previewWidth,previewHeight,title};
  });
  const labels=new Map(graph.edges.map(edge=>{
    const lines=wrapGraphText(graphEdgeText(edge),style.labelWidth,measure);
    return [edge.id,{lines,width:Math.ceil(Math.max(36,...lines.map(measure)))+20,height:lines.length*graphLineHeight+14}];
  }));
  const edges:ElkExtendedEdge[]=graph.edges.map(edge=>({id:edge.id,sources:[edge.source],targets:[edge.target],labels:[{id:edge.id+':label',text:labels.get(edge.id)!.lines.join('\n'),width:labels.get(edge.id)!.width,height:labels.get(edge.id)!.height}]}));
  const elk=await (layoutEngine??=import('elkjs/lib/elk.bundled.js').then(module=>new module.default()));
  const input:ElkNode={id:'graph',layoutOptions:{
    'elk.algorithm':'layered','elk.direction':'RIGHT','elk.edgeRouting':'ORTHOGONAL',
    'elk.spacing.nodeNode':String(style.spacing),'elk.layered.spacing.nodeNodeBetweenLayers':String(style.spacing),
    'elk.spacing.edgeLabel':'12','elk.spacing.labelNode':'12','elk.layered.spacing.edgeNodeBetweenLayers':'24',
    'elk.layered.edgeLabels.sideSelection':'SMART_DOWN','elk.padding':'[top=20,left=20,bottom=20,right=20]',
    'elk.separateConnectedComponents':'true'
  },children:nodes.map(({id,width,height})=>({id,width,height,...(id===entryId?{layoutOptions:{'elk.layered.layering.layerConstraint':'FIRST'}}:{})})),edges};
  const result=await elk.layout(input);
    return {
      width:result.width??0,height:result.height??0,
      nodes:(result.children??[]).map(node=>({...nodes.find(item=>item.id===node.id)!,x:node.x??0,y:node.y??0})),
      edges:(result.edges??[]).map(edge=>({
        id:edge.id,paths:(edge.sections??[]).map(section=>[section.startPoint,...(section.bendPoints??[]),section.endPoint]
          .map((point,index)=>(index?'L':'M')+point.x+' '+point.y).join(' ')),
        label:{...labels.get(edge.id)!,x:edge.labels?.[0]?.x??0,y:edge.labels?.[0]?.y??0}
      }))
    };
}
