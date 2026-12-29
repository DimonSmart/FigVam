using System.ComponentModel;
using System.Text.Json;
using FigVam.Application.Documents;
using FigVam.Domain.Components;
using FigVam.Domain.Preview;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace FigVam.Server.Mcp;

[McpServerToolType]
public sealed class McpRenderTools(IHttpContextAccessor accessor, IDocumentStructureQueries queries,
    IScreenCaptureService capture, PreviewSessionStore sessions)
{
    [McpServerTool(Name = "render_screen", ReadOnly = true),
     Description("Render a screen at its design dimensions in Light or Dark theme (default Light). Optional viewportWidth selects responsive breakpoints and changes the rendered width. Optional previewSessionId and previewSessionVersion render the current isolated Preview state at its effective viewport, including open disclosure popups and overlays. Without a session, optional numeric values, tab selections and transient partStates can be supplied. Use designDataPreview=true for read-only collection projection with editor outlines, without Preview state. Returns PNG and revision metadata without modifying the document.")]
    public async Task<CallToolResult> RenderScreen(Guid screenId, long? revision = null, string? theme = null, CancellationToken ct = default,
        Dictionary<Guid, double>? numericValues = null, Dictionary<Guid, ControlVisualState>? controlPartStates = null,
        Dictionary<Guid, Guid?>? tabSelections = null, Dictionary<Guid, ControlVisualState>? tabHeaderStates = null,
        IReadOnlyList<ControlPartStateOverride>? partStates = null, Guid? previewSessionId = null,
        long? previewSessionVersion = null, bool designDataPreview = false, int? viewportWidth = null)
    {
        if (viewportWidth is not null && (viewportWidth <= 0 || designDataPreview || previewSessionId is not null)) return Error("INVALID_QUERY");
        if (designDataPreview && (previewSessionId is not null || previewSessionVersion is not null || numericValues is not null || controlPartStates is not null || tabSelections is not null || tabHeaderStates is not null || partStates is not null)) return Error("INVALID_QUERY");
        if (theme is not null && theme is not ("Light" or "Dark")) return Error("INVALID_THEME");
        if (McpReadTools.ValidatePartStates(partStates) is { } invalid) return invalid;
        if (previewSessionId.HasValue != previewSessionVersion.HasValue) return Error("INVALID_PREVIEW_SESSION");
        var http = accessor.HttpContext!;
        var grant = (McpDocumentGrant)http.Items[McpServiceRegistration.GrantKey]!;
        var actor = new DocumentActor(grant.UserId);
        long target;
        int width, height;
        ScreenCaptureResult result;
        if (previewSessionId is Guid sessionId)
        {
            var owner = new PreviewSessionOwner(actor, grant.PreviewScope);
            var stored = await sessions.GetAsync(grant.DocumentId, sessionId, owner, ct);
            if (stored.State is not { } snapshot || snapshot.Version != previewSessionVersion)
                return Error(stored.Code == "OK" ? "PREVIEW_VERSION_CONFLICT" : stored.Code);
            target = snapshot.Preview.Revision;
            if ((revision is long requested && requested != target) || snapshot.Preview.Session.Selection.ScreenId != screenId)
                return Error("PREVIEW_SESSION_MISMATCH");
            var session = snapshot.Preview.Session;
            var viewport = session.Selection.Viewport;
            if (!HeadlessPreviewCapture.IsCaptureSizeAllowed(viewport.Width, viewport.Height)) return Error("IMAGE_TOO_LARGE");
            width = (int)Math.Ceiling(viewport.Width);
            height = (int)Math.Ceiling(viewport.Height);
            var values = session.Values.ToDictionary(pair => pair.Key, pair =>
                session.IsSensitiveTextInput(pair.Key) && pair.Value is not null ? new string('•', pair.Value.Length) : pair.Value);
            var combinedParts = snapshot.PartStates.Concat(partStates ?? [])
                .GroupBy(state => (state.NodeId, state.Role, state.TabId, state.PartKey, state.SurfaceId)).Select(group => group.Last()).ToArray();
            result = await capture.CaptureAsync(grant, target, session, values, ct,
                new(numericValues, controlPartStates, tabSelections, tabHeaderStates, combinedParts),
                snapshot.Preview.OverlaySurfaces, snapshot.Preview.PlaygroundAnchorId is not null ? snapshot.Preview.Data : null);
        }
        else
        {
            var screen = await queries.QueryAsync(grant.DocumentId, new("screen", screenId, Fields: "name,dimensions"), actor, ct);
            if (screen.Response is null)
                return Error(screen.Code == "FORBIDDEN" ? "ACCESS_DENIED" : "SCREEN_NOT_FOUND");
            target = revision ?? screen.Response.Revision;
            if (target != screen.Response.Revision) return Error("RENDER_REVISION_MISMATCH");
            var dimensions = screen.Response.Items.Single().Dimensions!;
            if (!HeadlessPreviewCapture.IsCaptureSizeAllowed(viewportWidth ?? dimensions.Width, dimensions.Height)) return Error("IMAGE_TOO_LARGE");
            width = viewportWidth ?? (int)Math.Ceiling(dimensions.Width);
            height = (int)Math.Ceiling(dimensions.Height);
            result = designDataPreview ? await capture.CaptureDesignAsync(grant, screenId, target, ct, theme)
                : numericValues is null && controlPartStates is null && tabSelections is null && tabHeaderStates is null && partStates is null
                ? await capture.CaptureAsync(grant, screenId, target, ct, theme, width, height)
                : await capture.CaptureWithOverridesAsync(grant, screenId, target,
                    new(numericValues, controlPartStates, tabSelections, tabHeaderStates, partStates), ct, theme, width, height);
        }
        if (grant.CaptureRevoked.IsCancellationRequested ||
            !await McpServiceRegistration.CanEditAsync(http.RequestServices, grant.DocumentId, grant.UserId, ct) ||
            grant.CaptureRevoked.IsCancellationRequested)
            return Error("ACCESS_DENIED");
        if (result.StateDiagnostic is { } diagnostic) return McpReadTools.StateError(diagnostic);
        if (result.Png is null) return Error(result.Code switch
        {
            "RENDERER_UNAVAILABLE" => "RENDER_UNAVAILABLE",
            "CAPTURE_TIMEOUT" => "RENDER_TIMEOUT",
            "CAPTURE_CANCELLED" => "RENDER_UNAVAILABLE",
            "CAPTURE_FAILED" => "RENDER_FAILED",
            _ => result.Code
        });
        if (result.Width != width || result.Height != height || result.Theme is not ("Light" or "Dark") ||
            (theme is not null && result.Theme != theme)) return Error("RENDER_FAILED");
        var metadata = JsonSerializer.SerializeToElement(new { screenId, revision = target, theme = result.Theme, width = result.Width, height = result.Height, fontDiagnostics = result.FontDiagnostics, renderDiagnostics = result.RenderDiagnostics });
        return new CallToolResult
        {
            Content = [ImageContentBlock.FromBytes(result.Png, "image/png")],
            StructuredContent = metadata
        };
    }

    private static CallToolResult Error(string code)
    {
        var message = code switch
        {
            "RENDER_UNAVAILABLE" => "The server Chromium renderer is unavailable. Install the matching Playwright Chromium and system dependencies.",
            "INVALID_THEME" => "Theme must be Light or Dark.",
            "INVALID_PART_STATE" => "Only Default, Hover, Pressed and Focused can be set for functional parts.",
            "INVALID_QUERY" => "Invalid runtime values, selections or state flags.",
            "ACCESS_DENIED" => "Document access was revoked or is no longer authorized.",
            "SCREEN_NOT_FOUND" => "The screen does not exist in this document.",
            "RENDER_REVISION_MISMATCH" => "The requested revision is not the rendered current revision. Read the current document and retry.",
            "RENDER_TIMEOUT" => "The renderer did not return a fresh image in time.",
            "IMAGE_TOO_LARGE" => "The PNG exceeds the configured image limit.",
            _ => "Screen capture failed. Retry the render request."
        };
        var data = JsonSerializer.SerializeToElement(new { status = "REJECTED", code, message });
        return new CallToolResult { IsError = true, StructuredContent = data, Content = [] };
    }
}
