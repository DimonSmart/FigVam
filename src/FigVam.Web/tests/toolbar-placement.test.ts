import { describe, expect, it } from 'vitest';
import { defaultToolbarPlacement, dockingGrid, floatingOffset, floatingPlacement, parseToolbarPlacement } from '../src/ui/toolbar-placement';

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
    expect(grid.positions.get('draw')).toEqual({ gridRow: 1, gridColumn: 1 });
    expect(grid.positions.get('canvas')).toEqual({ gridRow: 1, gridColumn: 2 });
    expect(grid.positions.get('other')).toEqual({ gridRow: 2, gridColumn: 3 });
    expect(grid.positions.has('floating')).toBe(false);
  });
  it('honors toolbar-specific default on missing or invalid preference', () => {
    const fallback = { mode: 'docked', edge: 'top' } as const;
    expect(parseToolbarPlacement(null, fallback)).toEqual(fallback);
    expect(parseToolbarPlacement('invalid', fallback)).toEqual(fallback);
  });
});
