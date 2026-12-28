import { describe, expect, it } from 'vitest';
import { panelLayout, withPanelCollapsed } from '../src/features/editor/workspace-panels';

const preferences = {
  widths: { left: 640, right: 640 },
  desktop: { left: false, right: false },
  compact: { left: true, right: true }
};

describe('workspace panel sizing', () => {
  it('reserves usable canvas space on desktop without changing saved widths', () => {
    for (const viewport of [1051, 1200, 1440, 1920]) {
      const layout = panelLayout(viewport, preferences);
      expect(layout.widths.left).toBeGreaterThanOrEqual(layout.min.left);
      expect(layout.widths.right).toBeGreaterThanOrEqual(layout.min.right);
      expect(viewport - layout.widths.left - layout.widths.right - 12).toBeGreaterThanOrEqual(320);
      expect(layout.widths.left).toBeLessThanOrEqual(layout.max.left);
      expect(layout.widths.right).toBeLessThanOrEqual(layout.max.right);
    }
    expect(preferences.widths).toEqual({ left: 640, right: 640 });
  });

  it('makes space available to the other side when a panel is closed', () => {
    const layout = panelLayout(1200, { ...preferences, desktop: { left: true, right: false } });
    expect(layout.widths.right).toBe(640);
    expect(layout.max.right).toBe(640);
  });

  it('uses exactly one narrow drawer without altering desktop preferences', () => {
    const old={...preferences,compact:{left:false,right:false}};
    for(const viewport of [320,390,768]){
      expect(panelLayout(viewport,old).collapsed).toEqual({left:true,right:false});
      const left=withPanelCollapsed(viewport,old,'left',value=>!value);
      expect(panelLayout(viewport,left).collapsed).toEqual({left:false,right:true});
      const right=withPanelCollapsed(viewport,left,'right',value=>!value);
      expect(panelLayout(viewport,right).collapsed).toEqual({left:true,right:false});
      const closed=withPanelCollapsed(viewport,right,'right',true);
      expect(panelLayout(viewport,closed).collapsed).toEqual({left:true,right:true});
      expect(panelLayout(1440,closed).collapsed).toEqual(preferences.desktop);
      expect(closed.widths).toEqual(preferences.widths);
    }
    expect(panelLayout(769,old).collapsed).toEqual({left:false,right:false});
  });

  it('keeps compact overlay visibility independent of desktop and within viewport', () => {
    const layout = panelLayout(390, preferences);
    expect(layout.compact).toBe(true);
    expect(layout.collapsed).toEqual({ left: true, right: true });
    expect(layout.widths.left).toBeLessThanOrEqual(390 * .82);
    expect(layout.widths.right).toBeLessThanOrEqual(390 * .82);
    expect(panelLayout(1440, preferences).collapsed).toEqual({ left: false, right: false });
  });
});
