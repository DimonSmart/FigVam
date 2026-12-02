using FigVam.Domain.Components;

namespace FigVam.Domain.Documents;

public enum TabHeaderPlacement { Top, Bottom, Left, Right }

// A tab's content container is its stable identity; there is no positional ID.
public sealed record TabItem(Guid ContentNodeId, string Title, bool Enabled = true,
    IReadOnlyDictionary<Guid, ComponentValue>? HeaderParameters = null,
    ControlTemplateAssignment? HeaderTemplate = null);

public sealed record TabControlDefinition(IReadOnlyList<TabItem> Tabs, Guid? DefaultTabId,
    TabHeaderPlacement Placement, ControlTemplateAssignment HeaderTemplate);

public sealed record TabHeaderOccurrence(Guid ControlId, Guid TabId, string Title, bool Enabled, bool Selected, TabHeaderPlacement Placement);

public static class TabControlSelection
{
    public static Guid? Initial(TabControlDefinition control) =>
        Normalize(control.Tabs, control.DefaultTabId);

    public static bool CanSelect(IReadOnlyList<TabItem> tabs, Guid? id) =>
        id is Guid target ? tabs.Any(t => t.ContentNodeId == target && t.Enabled) : !tabs.Any(t => t.Enabled);

    public static Guid? Normalize(IReadOnlyList<TabItem> tabs, Guid? activeId, int? previousIndex = null)
    {
        if (activeId is Guid id && CanSelect(tabs, id)) return id;
        if (tabs.Count == 0) return null;
        var index = -1;
        for (var i = 0; i < tabs.Count; i++)
            if (tabs[i].ContentNodeId == activeId) { index = i; break; }
        index = Math.Clamp(index >= 0 ? index : previousIndex ?? 0, 0, tabs.Count - 1);
        // Prefer the following item on an equal-distance tie.
        for (var distance = 0; distance < tabs.Count; distance++)
        {
            if (index + distance < tabs.Count && tabs[index + distance].Enabled)
                return tabs[index + distance].ContentNodeId;
            if (distance > 0 && index - distance >= 0 && tabs[index - distance].Enabled)
                return tabs[index - distance].ContentNodeId;
        }
        return null;
    }

    public static Guid? Move(IReadOnlyList<TabItem> tabs, Guid? activeId, int direction)
    {
        if (direction is not (-1 or 1)) throw new ArgumentOutOfRangeException(nameof(direction));
        var enabled = tabs.Where(t => t.Enabled).Select(t => t.ContentNodeId).ToArray();
        if (enabled.Length == 0) return null;
        var index = Array.FindIndex(enabled, id => id == activeId);
        if (index < 0) return direction > 0 ? enabled[0] : enabled[^1];
        return enabled[(index + direction + enabled.Length) % enabled.Length];
    }

    // A copied control must remap the tab ID embedded in a SetDemoValue
    // action, not only the action's target node ID.
    public static string? RemapDemoValue(TabControlDefinition? target, string? value, Func<Guid, Guid> map) =>
        target is not null && Guid.TryParse(value, out var tabId) && target.Tabs.Any(t => t.ContentNodeId == tabId)
            ? map(tabId).ToString("D") : value;

    public static IReadOnlyDictionary<string, ComponentValue> HeaderContext(TabItem tab, int index, Guid? activeId) =>
        new Dictionary<string, ComponentValue>(StringComparer.Ordinal)
        {
            ["Id"] = new ComponentText(tab.ContentNodeId.ToString("D")),
            ["Title"] = new ComponentText(tab.Title),
            ["Index"] = new ComponentNumber(index),
            ["Selected"] = new ComponentBool(tab.ContentNodeId == activeId),
            ["Enabled"] = new ComponentBool(tab.Enabled)
        };
}
