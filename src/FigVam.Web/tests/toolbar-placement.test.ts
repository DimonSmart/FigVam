import { describe, expect, it } from 'vitest';
import { defaultToolbarPlacement, dockingGrid, dockedPlacement, floatingOffset, floatingPlacement, parseToolbarPlacement } from '../src/ui/toolbar-placement';

describe('toolbar placement', () => {
  it('restores all four dock edges', () => {
    for (const edge of ['top', 'bottom', 'left', 'right']) {
      expect(parseToolbarPlacement(JSON.stringify({ mode: 'docked', edge }))).toEqual({ mode: 'docked', edge });
    }
  });
  it('ignores invalid storage and clamps floating coordinates', () => {
    for (const value of [null, 'invalid', '{}', '{"mode":"docked","edge":"center"}', '{"mode":"floating","x":1,"y":"bad"}']) {
      expect(parseToolbarPlacement(value)).toEqual(defaultToolbarPlacement);
    }
    expect(parseToolbarPlacement('{"mode":"floating","x":-1,"y":4}')).toEqual({ mode: 'floating', x: 0, y: 1 });
  });
  it('keeps floating controls inside the available space when resized', () => {
    const placement = { mode: 'floating', x: 1, y: 1 } as const;
    expect(floatingOffset(placement, { width: 800, height: 500 }, { width: 300, height: 40 })).toEqual({ x: 492, y: 452 });
    expect(floatingOffset(placement, { width: 350, height: 100 }, { width: 300, height: 40 })).toEqual({ x: 42, y: 52 });
  });
  it('converts an out-of-bounds drop into a reachable placement', () => {
    expect(floatingPlacement({ x: -40, y: 900 }, { width: 800, height: 500 }, { width: 300, height: 40 }))
      .toEqual({ mode: 'floating', x: 0, y: 1 });
    expect(floatingPlacement({ x: 300, y: 400 }, { width: 10, height: 10 }, { width: 30, height: 30 }))
      .toEqual({ mode: 'floating', x: 0, y: 0 });
  });
});

describe('multiple docked toolbars', () => {
  it('reserves independent tracks even on the same side', () => {
    const grid = dockingGrid([
      { id: 'draw', placement: { mode: 'docked', edge: 'left' } },
      { id: 'canvas', placement: { mode: 'docked', edge: 'left' } },
      { id: 'other', placement: { mode: 'docked', edge: 'bottom' } },
      { id: 'floating', placement: { mode: 'floating', x: 1, y: 1 } },
    ]);
    expect(grid.content).toEqual({ gridRow: 1, gridColumn: 3 });
    expect(grid.positions.get('draw')).toEqual({ gridRow: 1, gridColumn: 1, top: 0, alignSelf: 'start' });
    expect(grid.positions.get('canvas')).toEqual({ gridRow: 1, gridColumn: 2, top: 0, alignSelf: 'start' });
    expect(grid.positions.get('other')).toEqual({ gridRow: 2, gridColumn: 3, left: 0, justifySelf: 'start' });
    expect(grid.positions.has('floating')).toBe(false);
  });
  it('packs horizontal docks in order and wraps only when the available width is exhausted', () => {
    const tools = [
      { id: 'draw', placement: { mode: 'docked', edge: 'top' } },
      { id: 'canvas', placement: { mode: 'docked', edge: 'top' } },
      { id: 'third', placement: { mode: 'docked', edge: 'top' } },
      { id: 'bottomA', placement: { mode: 'docked', edge: 'bottom' } },
      { id: 'bottomB', placement: { mode: 'docked', edge: 'bottom' } },
    ] as const;
    const widths = { draw: 400, canvas: 350, third: 200, bottomA: 300, bottomB: 450 };
    const grid = dockingGrid(tools, 754, widths);
    expect(grid.rows).toBe('auto auto minmax(0, 1fr) auto');
    expect(grid.positions.get('draw')).toEqual({ gridRow: 1, gridColumn: 1, left: 0, justifySelf: 'start' });
    expect(grid.positions.get('canvas')).toEqual({ gridRow: 1, gridColumn: 1, left: 404, justifySelf: 'start' });
    expect(grid.positions.get('third')).toEqual({ gridRow: 2, gridColumn: 1, left: 0, justifySelf: 'start' });
    expect(grid.positions.get('bottomB')).toEqual({ gridRow: 4, gridColumn: 1, left: 304, justifySelf: 'start' });
    const narrow = dockingGrid(tools, 753, widths);
    expect(narrow.positions.get('draw')?.gridRow).toBe(1);
    expect(narrow.positions.get('canvas')?.gridRow).toBe(2);
    expect(narrow.positions.get('bottomB')?.gridRow).toBe(5);
    expect(dockingGrid(tools, 1200, widths).content.gridRow).toBe(2);
    expect(dockingGrid(tools).content.gridRow).toBe(4);
  });
  it('honors toolbar-specific default on missing or invalid preference', () => {
    const fallback = { mode: 'docked', edge: 'top' } as const;
    expect(parseToolbarPlacement(null, fallback)).toEqual(fallback);
    expect(parseToolbarPlacement('invalid', fallback)).toEqual(fallback);
  });
});

describe('positions along a dock edge',()=>{
  it('restores positions, normalizes invalid values and migrates legacy preferences',()=>{
    const fallback={mode:'docked',edge:'top',position:1} as const;
    expect(parseToolbarPlacement('{"mode":"docked","edge":"bottom"}',fallback)).toEqual({mode:'docked',edge:'bottom',position:1});
    expect(parseToolbarPlacement('{"mode":"docked","edge":"top","position":1.5}')).toEqual({mode:'docked',edge:'top',position:1});
    expect(dockedPlacement('top',{x:350,y:0},{width:1000,height:500},{width:300,height:32})).toEqual({mode:'docked',edge:'top',position:.5});
    expect(dockedPlacement('right',{x:700,y:300},{width:1000,height:500},{width:40,height:200})).toEqual({mode:'docked',edge:'right',position:1});
  });
  it('preserves independent positions, resolves collisions and wraps only when necessary',()=>{
    const tools=[
      {id:'right',placement:{mode:'docked',edge:'top',position:1}},
      {id:'center',placement:{mode:'docked',edge:'top',position:.5}}
    ] as const;
    const sizes={right:200,center:200};
    const wide=dockingGrid(tools,1000,sizes);
    expect(wide.positions.get('center')?.left).toBe(400);
    expect(wide.positions.get('right')?.left).toBe(800);
    const compact=dockingGrid(tools,404,sizes);
    expect(compact.positions.get('center')?.left).toBe(0);
    expect(compact.positions.get('right')?.left).toBe(204);
    const narrow=dockingGrid(tools,403,sizes);
    expect(narrow.positions.get('right')?.gridRow).toBe(2);
    expect(dockingGrid(tools,1000,sizes).positions).toEqual(wide.positions);
    const side=dockingGrid([{id:'side',placement:{mode:'docked',edge:'right',position:.75}}],1000,{},500,{side:100});
    expect(side.positions.get('side')?.top).toBe(300);
  });
});
