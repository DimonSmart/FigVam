export const dockEdges = ['top', 'bottom', 'left', 'right'] as const;
export type DockEdge = typeof dockEdges[number];
export type ToolbarPlacement = { mode: 'docked'; edge: DockEdge } | { mode: 'floating'; x: number; y: number };

export const defaultToolbarPlacement: ToolbarPlacement = { mode: 'floating', x: 1, y: 1 };
const clamp = (value: number) => Math.min(1, Math.max(0, value));
export function isDockEdge(value: unknown): value is DockEdge {
  return dockEdges.some(edge => edge === value);
}
export function parseToolbarPlacement(value: string | null): ToolbarPlacement {
  try {
    const parsed: unknown = JSON.parse(value ?? 'null');
    if (parsed && typeof parsed === 'object' && 'mode' in parsed) {
      if (parsed.mode === 'docked' && 'edge' in parsed && isDockEdge(parsed.edge)) {
        return { mode: 'docked', edge: parsed.edge };
      }
      if (parsed.mode === 'floating' && 'x' in parsed && 'y' in parsed &&
          typeof parsed.x === 'number' && typeof parsed.y === 'number' &&
          Number.isFinite(parsed.x) && Number.isFinite(parsed.y)) {
        return { mode: 'floating', x: clamp(parsed.x), y: clamp(parsed.y) };
      }
    }
  } catch { /* Invalid or obsolete local preference. */ }
  return defaultToolbarPlacement;
}

export const toolbarInset = 8;
type Size = { width: number; height: number };
type Point = { x: number; y: number };
function availableTravel(surface: Size, panel: Size): Size {
  return { width: Math.max(0, surface.width - panel.width - 2 * toolbarInset),
    height: Math.max(0, surface.height - panel.height - 2 * toolbarInset) };
}
export function floatingOffset(placement: Extract<ToolbarPlacement, { mode: 'floating' }>, surface: Size, panel: Size): Point {
  const travel = availableTravel(surface, panel);
  return { x: toolbarInset + travel.width * clamp(placement.x), y: toolbarInset + travel.height * clamp(placement.y) };
}
export function floatingPlacement(offset: Point, surface: Size, panel: Size): ToolbarPlacement {
  const travel = availableTravel(surface, panel);
  return { mode: 'floating',
    x: travel.width ? clamp((offset.x - toolbarInset) / travel.width) : 0,
    y: travel.height ? clamp((offset.y - toolbarInset) / travel.height) : 0 };
}
