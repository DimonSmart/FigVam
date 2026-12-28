import {describe,it,expect} from 'vitest';
import type {PathValue} from '../src/core/tokens/token-model';
import {pathData,splitSegment,segmentAt,segmentPoint,moveAnchor,moveHandle,makeSmooth,normalizeDraft} from '../src/canvas/path-geometry';
const mixed:PathValue={type:'path',closed:false,points:[{x:0,y:1},{x:.3,y:1,outgoing:{x:.5,y:0}},{x:1,y:1,incoming:{x:.7,y:0}}]};
describe('Bezier path geometry',()=>{
  it('keeps straight and cubic segments in a single path',()=>expect(pathData(mixed)).toBe('M 0 1 L 0.3 1 C 0.5 0 0.7 0 1 1'));
  it('inserting on a cubic segment preserves its geometry',()=>{
    const t=.4,split=splitSegment(mixed,1,t),[a,b]=segmentAt(mixed,1),[c,d]=segmentAt(split,1),[e,f]=segmentAt(split,2);
    expect(split.points).toHaveLength(4);
    for(let i=0;i<=10;i++){
      const x=i/10,p=segmentPoint(a,b,x),q=x<=t?segmentPoint(c,d,x/t):segmentPoint(e,f,(x-t)/(1-t));
      expect(p.x).toBeCloseTo(q.x,10);expect(p.y).toBeCloseTo(q.y,10);
    }
  });
  it('moves an anchor and linked handles together; a smooth handle stays aligned unless broken',()=>{
    const smooth=makeSmooth(mixed,1),point=smooth.points[1]!,moved=moveAnchor(smooth,1,{x:.35,y:.8});
    expect(moved.points[1]!.incoming!.x-point.incoming!.x).toBeCloseTo(.05);
    const changed=moveHandle(moved,1,'outgoing',{x:.7,y:.2}),p=changed.points[1]!;
    const a=p.incoming!,b=p.outgoing!;
    expect((a.x-p.x)*(b.y-p.y)-(a.y-p.y)*(b.x-p.x)).toBeCloseTo(0,10);
    expect(moveHandle(changed,1,'outgoing',{x:.6,y:.4},true).points[1]!.smooth).toBe(false);
  });
  it('normalizes pen-drawn coordinates with control points into a stable bounding box',()=>{
    const n=normalizeDraft([{x:100,y:100},{x:200,y:130,incoming:{x:140,y:150},outgoing:{x:260,y:110},smooth:true}],false);
    expect(n).toMatchObject({x:100,y:100,width:160,height:50});
    expect(n.path.points[1]).toMatchObject({x:.625,y:.6,smooth:true});
  });
});
