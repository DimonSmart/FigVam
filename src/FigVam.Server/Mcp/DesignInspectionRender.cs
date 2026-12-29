using FigVam.Application.Documents;

namespace FigVam.Server.Mcp;

// Reuse existing renderer, authorization and capture limits. No extra browser
// service and no returned image; exact text-line metrics are intentionally not invented.
public sealed class DesignInspectionRender(IScreenCaptureService capture) : IDesignInspectionRender
{
    public async Task<DesignInspectionRenderResult> InspectAsync(Guid documentId, Guid screenId, long revision,
        DocumentActor actor, string theme, int width, int height, CancellationToken cancellationToken)
    {
        var result = await capture.CaptureWithOverridesAsync(new McpDocumentGrant(documentId, actor.Id), screenId, revision,
            new ScreenCaptureOverrides { MeasureText = true }, cancellationToken, theme, width, height);
        return new(result.Code, result.FontDiagnostics, result.TextMeasurements);
    }
}
