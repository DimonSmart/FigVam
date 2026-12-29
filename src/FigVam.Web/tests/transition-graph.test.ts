import { describe, expect, it } from 'vitest';
import { projectTransitionGraph } from '../src/features/guided/transition-graph-model';
import { layoutTransitionGraph, wrapGraphText } from '../src/features/guided/transition-graph-layout';
import type { GuideScreen } from '../src/features/guided/guided-workspace';
import type { ActionDraft, ScenarioDraft } from '../src/features/interactions/interaction-model';

const screen=(id:string):GuideScreen=>({id,type:'screen',label:'Page / '+id,name:id,dimensions:{width:390,height:844}});
const scenario=(screenId:string,id:string,...actions:ActionDraft[]):ScenarioDraft=>({id,screenId,nodeId:id,event:0,actions});
const navigate=(screenId:string):ActionDraft=>({type:'navigate',screenId});
const measure=(text:string)=>[...text].length*7;

describe('authored transition graph',()=>{
  it('distinguishes local actions, overlays, explicit self-routes, conditional and parallel transitions',()=>{
    const graph=projectTransitionGraph(['A','B','C','Detached'].map(screen),[
      scenario('A','s1',navigate('B'),{type:'setVariable'}),
      scenario('A','s2',{type:'if',condition:{type:'literal',value:{type:0,boolean:true}},thenActions:[navigate('B')],elseActions:[navigate('C')]}),
      scenario('B','s3',navigate('A'),navigate('B')),
      scenario('A','s4',{type:'openOverlay',screenId:'C'}),
      scenario('C','s5',{type:'closeOverlay'},{type:'resetPreview'})
    ],new Map([['s1','Continue'],['s2','Submit']]));
    expect(graph.nodes).toHaveLength(4);
    expect(graph.nodes.find(node=>node.screen.id==='A')?.local).toHaveLength(1);
    expect(graph.nodes.find(node=>node.screen.id==='C')).toMatchObject({overlay:true,local:[{path:'1'},{path:'2'}]});
    expect(graph.edges).toHaveLength(5);
    expect(graph.edges.find(edge=>edge.source==='A'&&edge.target==='B')?.actions).toMatchObject([{trigger:'Continue'},{trigger:'Submit',condition:expect.stringContaining('true')}]);
    expect(graph.edges.filter(edge=>edge.source==='B'&&edge.target==='B')).toHaveLength(1);
    expect(graph.edges.filter(edge=>edge.source==='C')).toHaveLength(0);
  });
  it('renders no edges for empty and disconnected screens',async()=>{
    expect(projectTransitionGraph([],[],new Map())).toEqual({nodes:[],edges:[]});
    const graph=projectTransitionGraph(['A','B'].map(screen),[],new Map());
    const layout=await layoutTransitionGraph(graph,'balanced',measure);
    expect(layout.nodes).toHaveLength(2); expect(layout.edges).toEqual([]);
  });
  it('fits wrapped labels without overlapping any card in a cyclic busy graph',async()=>{
    const screens=Array.from({length:10},(_,i)=>screen('S'+i));
    const scenarios=screens.flatMap((source,index)=>[1,2,4].map(shift=>scenario(source.id,source.id+'-'+shift,navigate(screens[(index+shift)%screens.length]!.id))));
    scenarios.push(scenario('S0','self',navigate('S0')),scenario('S0','overlay',{type:'openOverlay',screenId:'S1'}));
    const graph=projectTransitionGraph(screens,scenarios,new Map(scenarios.map(s=>[s.nodeId,'Click long label for '+s.nodeId])));
    for(const preset of ['screens','balanced','transitions'] as const){
      const layout=await layoutTransitionGraph(graph,preset,measure,'S0');
      expect(layout.edges).toHaveLength(graph.edges.length);
      expect(layout.nodes).toHaveLength(screens.length);
      expect(layout.nodes.find(node=>node.id==='S0')!.x).toBe(Math.min(...layout.nodes.map(node=>node.x)));
      for(const edge of layout.edges){
        expect(edge.paths.length).toBeGreaterThan(0);
        const box=edge.label;
        expect(box.x).toBeGreaterThanOrEqual(-1);expect(box.y).toBeGreaterThanOrEqual(-1);
        for(const node of layout.nodes){
          expect(box.x+box.width<=node.x+1||node.x+node.width<=box.x+1||
            box.y+box.height<=node.y+1||node.y+node.height<=box.y+1).toBe(true);
        }
        for(const other of layout.edges.filter(item=>item.id!==edge.id)){
          const label=other.label;
          expect(box.x+box.width<=label.x+1||label.x+label.width<=box.x+1||
            box.y+box.height<=label.y+1||label.y+label.height<=box.y+1).toBe(true);
        }
      }
    }
  });
  it('wraps long words and limits labels while full details remain available',()=>{
    const lines=wrapGraphText('averylongword repeat words here',42,measure,3);
    expect(lines).toHaveLength(3);expect(lines.at(-1)).toMatch(/…$/);
    expect(lines.every(line=>measure(line)<=42)).toBe(true);
  });
});
