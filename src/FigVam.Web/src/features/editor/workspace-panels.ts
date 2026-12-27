import { useEffect, useState } from 'react';

export type PanelSide = 'left' | 'right';
type Visibility = Record<PanelSide, boolean>;
interface PanelPreferences {
  widths: Record<PanelSide, number | null>;
  desktop: Visibility;
  compact: Visibility;
}
const storageKey = 'figvam.workspace.panels';
const sides = ['left', 'right'] as const;
const minimum = { left: 180, right: 240 };
const maximum = 640;
const compactBreakpoint = 1050;
const drawerBreakpoint = 768;
const expandedRail = 6;
const collapsedRail = 10;
const defaults = (): PanelPreferences => ({
  widths: { left: null, right: null },
  desktop: { left: false, right: false },
  compact: { left: true, right: true }
});
function widthValue(value: unknown): number | null {
  return typeof value === 'number' && Number.isFinite(value)
    ? Math.max(100, Math.min(maximum, Math.round(value))) : null;
}
function readPreferences(): PanelPreferences {
  const result = defaults();
  try {
    const saved = JSON.parse(localStorage.getItem(storageKey) ?? 'null') as Partial<PanelPreferences> | null;
    for (const side of sides) {
      result.widths[side] = widthValue(saved?.widths?.[side]);
      for (const mode of ['desktop', 'compact'] as const) {
        const value = saved?.[mode]?.[side];
        if (typeof value === 'boolean') result[mode][side] = value;
      }
    }
  } catch { /* Local settings may be unavailable. */ }
  return result;
}

const clamp = (value: number, min: number, max: number) => Math.round(Math.max(min, Math.min(max, value)));

/** Local chrome only: neither resizing nor collapsing changes the document. */
export function panelLayout(viewport: number, preferences: PanelPreferences) {
  const compact = viewport <= compactBreakpoint;
  const drawer = viewport <= drawerBreakpoint;
  const saved = preferences[compact ? 'compact' : 'desktop'];
  // Older compact preferences may have both panels open. A narrow drawer never overlaps its sibling.
  const collapsed = drawer && !saved.left && !saved.right ? {left:true,right:false} : saved;
  const defaultWidths = compact ? { left: 290, right: 290 }
    : viewport <= 1240 ? { left: 237, right: 283 } : { left: 260, right: 304 };
  const maxCompact = Math.max(100, Math.min(maximum, Math.floor(viewport * .82) - expandedRail));
  const min = compact ? {
    left: Math.min(minimum.left, maxCompact), right: Math.min(minimum.right, maxCompact)
  } : minimum;
  const widths = {
    left: clamp(preferences.widths.left ?? defaultWidths.left, min.left, compact ? maxCompact : maximum),
    right: clamp(preferences.widths.right ?? defaultWidths.right, min.right, compact ? maxCompact : maximum)
  };
  // On desktop leave usable canvas space, including the divider rails.
  const available = viewport - 320 - (collapsed.left ? collapsedRail : expandedRail) - (collapsed.right ? collapsedRail : expandedRail);
  if (!compact) {
    const open = sides.filter(side => !collapsed[side]);
    const total = open.reduce((sum, side) => sum + widths[side], 0);
    const slack = open.reduce((sum, side) => sum + widths[side] - min[side], 0);
    if (total > available && slack > 0) {
      const fraction = Math.min(1, (total - available) / slack);
      for (const side of open) widths[side] = Math.floor(widths[side] - (widths[side] - min[side]) * fraction);
    }
  }
  const max = compact ? { left: maxCompact, right: maxCompact } : {
    left: Math.max(min.left, Math.min(maximum, available - (collapsed.right ? 0 : widths.right))),
    right: Math.max(min.right, Math.min(maximum, available - (collapsed.left ? 0 : widths.left)))
  };
  return { compact, drawer, collapsed, widths, min, max };
}

export function withPanelCollapsed(viewport: number, preferences: PanelPreferences, side: PanelSide,
  value: boolean | ((current: boolean) => boolean)): PanelPreferences {
  const {compact,drawer,collapsed}=panelLayout(viewport,preferences);
  const mode=compact?'compact':'desktop';
  const next=typeof value==='function'?value(collapsed[side]):value;
  const visibility={...collapsed,[side]:next};
  if(drawer&&!next)visibility[side==='left'?'right':'left']=true;
  return {...preferences,[mode]:visibility};
}

export function useWorkspacePanels() {
  const [preferences, setPreferences] = useState(readPreferences);
  const [viewport, setViewport] = useState(() => window.innerWidth);
  useEffect(() => {
    const update = () => setViewport(window.innerWidth);
    window.addEventListener('resize', update);
    return () => window.removeEventListener('resize', update);
  }, []);
  useEffect(() => {
    try { localStorage.setItem(storageKey, JSON.stringify(preferences)); } catch { /* Local settings only. */ }
  }, [preferences]);
  const layout = panelLayout(viewport, preferences);
  function setCollapsed(side: PanelSide, value: boolean | ((current: boolean) => boolean)) {
    setPreferences(current => withPanelCollapsed(window.innerWidth,current,side,value));
  }
  function resize(side: PanelSide, width: number) {
    setPreferences(current => {
      const limits = panelLayout(window.innerWidth, current);
      return { ...current, widths: { ...current.widths, [side]: clamp(width, limits.min[side], limits.max[side]) } };
    });
  }
  return { ...layout, setCollapsed, resize };
}
