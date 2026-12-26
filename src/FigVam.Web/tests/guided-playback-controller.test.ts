import { afterEach, describe, expect, it, vi } from 'vitest';
import { createGuidedPlayback } from '../src/canvas/guided-playback-controller';
import type { GuidedScenario, GuidedView } from '../src/canvas/guided-preview';
import type { ConfirmedPreviewSession } from '../src/canvas/preview-session-controller';

const screenId='screen';
const scenario:GuidedScenario={id:'guide',name:'Guide',startScreenId:screenId,steps:[
  {action:'banner',screenId,text:'First',durationMs:4000},
  {action:'banner',screenId,text:'Second',durationMs:4000},
]};
function player(guide=scenario){
  let view:GuidedView|undefined;
  const confirmed={sessionId:'session',version:1,preview:{session:{selection:{screenId},variableValues:{}}}} as unknown as ConfirmedPreviewSession;
  const playback=createGuidedPlayback({
    chrome:{patch:state=>{view=state.guided;}},
    host:{dataset:{previewSessionId:'session',previewSessionVersion:'1'}} as unknown as HTMLElement,
    baseSurface:'base',occurrences:()=>[],screenId:()=>screenId,confirmed:()=>confirmed,execute:vi.fn(async()=>{}),
  });
  playback.begin(guide,'watch',{speed:2,highlights:true,pauseMs:2000});
  playback.rendered(screenId);
  return {playback,view:()=>view};
}
afterEach(()=>vi.useRealTimers());
describe('guided playback pause',()=>{
  it('resumes with the remaining scaled delay after repeated pauses',()=>{
    vi.useFakeTimers({toFake:['setTimeout','clearTimeout','performance']});
    const {playback,view}=player();
    vi.advanceTimersByTime(700);
    playback.togglePause();
    expect(view()).toMatchObject({index:1,paused:true});
    vi.advanceTimersByTime(5000);
    expect(view()?.index).toBe(1);
    playback.togglePause();
    vi.advanceTimersByTime(300);
    playback.togglePause();
    vi.advanceTimersByTime(5000);
    playback.togglePause();
    vi.advanceTimersByTime(999);
    expect(view()?.index).toBe(1);
    vi.advanceTimersByTime(1);
    expect(view()).toMatchObject({index:2,paused:false});
    vi.advanceTimersByTime(2000);
    expect(view()?.phase).toBe('complete');
  });
  it('allows one manual step while paused without starting the next timer',()=>{
    vi.useFakeTimers({toFake:['setTimeout','clearTimeout','performance']});
    const {playback,view}=player();
    playback.togglePause();
    playback.advance();
    vi.advanceTimersByTime(10000);
    expect(view()).toMatchObject({index:2,paused:true,phase:'step'});
    playback.togglePause();
    vi.advanceTimersByTime(1999);
    expect(view()?.phase).toBe('step');
    vi.advanceTimersByTime(1);
    expect(view()?.phase).toBe('complete');
  });
  it('does not perform an automatic precondition check when paused',()=>{
    vi.useFakeTimers({toFake:['setTimeout','clearTimeout','performance']});
    const {playback,view}=player({...scenario,steps:[scenario.steps[0]!,{action:'require',screenId,text:''},scenario.steps[1]!]});
    playback.togglePause();
    playback.advance();
    expect(view()).toMatchObject({index:2,action:'require',paused:true});
    playback.togglePause();
    expect(view()).toMatchObject({index:3,action:'banner',paused:false});
    playback.stop();
    vi.advanceTimersByTime(10000);
    expect(view()).toBeUndefined();
  });
});
