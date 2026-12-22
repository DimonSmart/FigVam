export const dockEdges = ['top', 'bottom', 'left', 'right'] as const;
export type DockEdge = typeof dockEdges[number];
export type ToolbarPlacement = { mode: 'docked'; edge: DockEdge; position?: number } | { mode: 'floating'; x: number; y: number };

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
        const position = 'position' in parsed && typeof parsed.position === 'number' && Number.isFinite(parsed.position)
          ? clamp(parsed.position) : fallback.mode === 'docked' ? fallback.position : undefined;
        return { mode: 'docked', edge: parsed.edge, ...(position === undefined ? {} : { position }) };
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
type GridPosition = { gridRow: number; gridColumn: number; left?: number; top?: number; justifySelf?: 'start' | 'end'; alignSelf?: 'start' };

const alongEdge = (toolbar: PositionedToolbar) => toolbar.placement.mode === 'docked' ? toolbar.placement.position ?? 0 : 0;
export function dockedPlacement(edge: DockEdge, offset: Point, surface: Size, panel: Size): ToolbarPlacement {
  const horizontal = edge === 'top' || edge === 'bottom';
  const travel = horizontal ? surface.width - panel.width : surface.height - panel.height;
  const start = horizontal ? offset.x : offset.y;
  return { mode: 'docked', edge, position: travel > 0 ? clamp(start / travel) : 0 };
}

type RowItem = { toolbar: PositionedToolbar; width: number; left: number };
function horizontalRows(toolbars: readonly PositionedToolbar[], width: number, panelWidths: Readonly<Record<string, number | undefined>>) {
  const rows: RowItem[][] = [];
  let used = 0;
  // Stable order for coincident placements; different positions are ordered by the user's drop.
  for (const toolbar of [...toolbars].sort((a,b)=>alongEdge(a)-alongEdge(b))) {
    const panelWidth = panelWidths[toolbar.id] || Infinity;
    const row = rows.at(-1);
    if (!row || used + horizontalToolbarGap + panelWidth > width) {
      rows.push([{ toolbar, width: panelWidth, left: 0 }]);
      used = panelWidth;
    } else {
      row.push({ toolbar, width: panelWidth, left: 0 });
      used += horizontalToolbarGap + panelWidth;
    }
  }
  for(const row of rows){
    if(row.some(item=>!Number.isFinite(item.width)))continue;
    let end=0;
    for(const [index,item] of row.entries()){
      const preferred=alongEdge(item.toolbar)*Math.max(0,width-item.width);
      item.left=Math.max(preferred,index?end+horizontalToolbarGap:0);
      end=item.left+item.width;
    }
    // When the preferred positions collide at the right edge, shift the
    // preceding items left, keeping their order and the full toolbar widths.
    for(let i=row.length-1;i>=0;i--){
      const item=row[i]!, next=row[i+1];
      item.left=Math.max(0,Math.min(item.left,(next?next.left-horizontalToolbarGap:width)-item.width));
    }
  }
  return rows;
}

/** Horizontal docks share rows when they fit; side docks retain independent
 * columns. Positions along each edge are relative and survive viewport resizing. */
export function dockingGrid(toolbars: readonly PositionedToolbar[], width = 0, panelWidths: Readonly<Record<string, number | undefined>> = {},
  height = 0, panelHeights: Readonly<Record<string, number | undefined>> = {}) {
  const at = (edge: DockEdge) => toolbars.filter(t => t.placement.mode === 'docked' && t.placement.edge === edge);
  const top = horizontalRows(at('top'), width, panelWidths), bottom = horizontalRows(at('bottom'), width, panelWidths);
  const left = at('left'), right = at('right');
  const content = { gridRow: top.length + 1, gridColumn: left.length + 1 };
  const rows = [...top.map(() => 'auto'), 'minmax(0, 1fr)', ...bottom.map(() => 'auto')].join(' ');
  const columns = [...left.map(() => 'auto'), 'minmax(0, 1fr)', ...right.map(() => 'auto')].join(' ');
  const positions = new Map<string, GridPosition>();
  const placeRows = (groups: ReturnType<typeof horizontalRows>, firstRow: number) => {
    groups.forEach((group, i) => group.forEach(item => positions.set(item.toolbar.id, {
      gridRow: firstRow + i, gridColumn: content.gridColumn,
      left: Math.round(item.left), justifySelf: 'start'
    })));
  };
  placeRows(top, 1);
  placeRows(bottom, content.gridRow + 1);
  const sidePosition = (t: PositionedToolbar, column: number) => ({
    gridRow: content.gridRow, gridColumn: column,
    top: Math.round(alongEdge(t)*Math.max(0,height-(panelHeights[t.id]??height))), alignSelf: 'start' as const
  });
  left.forEach((t, i) => positions.set(t.id, sidePosition(t,i+1)));
  right.forEach((t, i) => positions.set(t.id, sidePosition(t,content.gridColumn+i+1)));
  return { rows, columns, content, positions };
}
