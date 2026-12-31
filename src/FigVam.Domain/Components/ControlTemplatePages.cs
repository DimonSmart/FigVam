using FigVam.Domain.Documents;

namespace FigVam.Domain.Components;

internal static class ControlTemplatePages
{
    internal const string Name = "Control Templates";

    public static IReadOnlyList<PageStructure> AddScreen(DocumentStructure document, Guid newPageId, Guid screenId,
        bool sharedTemplatePage = true)
    {
        // Old NodeAdded events must retain their original per-template page allocation.
        var existing = sharedTemplatePage ? document.Pages.FirstOrDefault(p => p.Name == Name) : null;
        return existing is null
            ? [.. document.Pages, new PageStructure(newPageId, [screenId]) { Name = Name }]
            : document.Pages.Select(p => p.Id == existing.Id
                ? p with { ScreenIds = [.. p.ScreenIds, screenId] }
                : p).ToArray();
    }
}
