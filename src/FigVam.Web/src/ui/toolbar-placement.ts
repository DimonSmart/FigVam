export const dockEdges = ['top', 'bottom', 'left', 'right'] as const;
export type DockEdge = typeof dockEdges[number];
export type ToolbarPlacement = { mode: 'docked'; edge: DockEdge } | { mode: 'floating'; x: number; y: number };

export const defaultToolbarPlacement: ToolbarPlacement = { mode: 'floating', x: 1, y: 1 };
const clamp = (value: number) => Math.min(1, Math.max(0, value));
export function isDockEdge(value: unknown): value is DockEdge {
  return dockEdges.some(edge => edge === value);
}
export function parseToolbarPlacement(value: string | null, fallback: ToolbarPlacement = defaultToolbarPlacement): ToolbarPlacement {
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
  return fallback;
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

const horizontalToolbarGap = 4;
type PositionedToolbar = { id: string; placement: ToolbarPlacement };
type GridPosition = { gridRow: number; gridColumn: number; left?: number; justifySelf?: 'start' };

function horizontalRows(toolbars: readonly PositionedToolbar[], width: number, panelWidths: Readonly<Record<string, number | undefined>>) {
  const rows: { id: string; left: number }[][] = [];
  let used = 0;
  for (const toolbar of toolbars) {
    const panelWidth = panelWidths[toolbar.id] || Infinity;
    const left = used + horizontalToolbarGap;
    const row = rows.at(-1);
    if (!row || left + panelWidth > width) {
      rows.push([{ id: toolbar.id, left: 0 }]);
      used = panelWidth;
    } else {
      row.push({ id: toolbar.id, left });
      used = left + panelWidth;
    }
  }
  return rows;
}

/** Horizontal docks share rows when they fit; side docks retain independent columns. */
export function dockingGrid(toolbars: readonly PositionedToolbar[], width = 0, panelWidths: Readonly<Record<string, number | undefined>> = {}) {
  const at = (edge: DockEdge) => toolbars.filter(t => t.placement.mode === 'docked' && t.placement.edge === edge);
  const top = horizontalRows(at('top'), width, panelWidths), bottom = horizontalRows(at('bottom'), width, panelWidths);
  const left = at('left'), right = at('right');
  const content = { gridRow: top.length + 1, gridColumn: left.length + 1 };
  const rows = [...top.map(() => 'auto'), 'minmax(0, 1fr)', ...bottom.map(() => 'auto')].join(' ');
  const columns = [...left.map(() => 'auto'), 'minmax(0, 1fr)', ...right.map(() => 'auto')].join(' ');
  const positions = new Map<string, GridPosition>();
  const placeRows = (groups: ReturnType<typeof horizontalRows>, firstRow: number) => {
    groups.forEach((group, i) => group.forEach(toolbar => positions.set(toolbar.id, {
      gridRow: firstRow + i, gridColumn: content.gridColumn,
      ...(group.length > 1 ? { left: toolbar.left, justifySelf: 'start' as const } : {})
    })));
  };
  placeRows(top, 1);
  placeRows(bottom, content.gridRow + 1);
  left.forEach((t, i) => positions.set(t.id, { gridRow: content.gridRow, gridColumn: i + 1 }));
  right.forEach((t, i) => positions.set(t.id, { gridRow: content.gridRow, gridColumn: content.gridColumn + i + 1 }));
  return { rows, columns, content, positions };
}
