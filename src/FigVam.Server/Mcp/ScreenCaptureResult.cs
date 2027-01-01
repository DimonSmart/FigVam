using FigVam.Application.Documents;
using FigVam.Domain.Components;
using FigVam.Domain.Documents;
using FigVam.Domain.Preview;
using FigVam.Domain.Layout;
using FigVam.VisualCompare;

namespace FigVam.Server.Mcp;

public sealed record ScreenCaptureResult(string Code, byte[]? Png = null, int Width = 0, int Height = 0, string? Theme = null, SemanticStateDiagnostic? StateDiagnostic = null)
{
    internal IReadOnlyList<AntialiasGeometryRegion> ComparisonGeometry { get; init; } = [];
    internal IReadOnlyList<ScreenCaptureNode> LayoutNodes { get; init; } = [];
    internal IReadOnlyList<DesignTextMeasurement> TextMeasurements { get; init; } = [];
    public IReadOnlyList<string> FontDiagnostics { get; init; } = [];
    public IReadOnlyList<LayoutDiagnostic> RenderDiagnostics { get; init; } = [];
    public const int MaxPngBytes = DocumentAssetValidator.MaxAssetBytes;

    public static ScreenCaptureResult FromPng(byte[] bytes)
    {
        if (bytes.Length > MaxPngBytes) return new("IMAGE_TOO_LARGE");
        var image = SafeRasterImage.InspectCapture(bytes);
        return image is null ? new("CAPTURE_FAILED") : new("OK", bytes, image.Width, image.Height);
    }
}

internal sealed record ScreenCaptureNode(Guid NodeId, string? Name, Guid SurfaceId, LayoutRect Bounds);

public sealed record ScreenCaptureOverrides(
    IReadOnlyDictionary<Guid, double>? NumericValues = null,
    IReadOnlyDictionary<Guid, ControlVisualState>? ControlPartStates = null,
    IReadOnlyDictionary<Guid, Guid?>? TabSelections = null,
    IReadOnlyDictionary<Guid, ControlVisualState>? TabHeaderStates = null,
    IReadOnlyList<ControlPartStateOverride>? PartStates = null)
{
    internal bool MeasureText { get; init; }
    internal bool MeasureComparisonGeometry { get; init; }
}

public interface IScreenCaptureService
{
    Task<ScreenCaptureResult> CaptureDesignAsync(McpDocumentGrant grant, Guid screenId, long revision, CancellationToken ct, string? theme = null)
        => Task.FromResult(new ScreenCaptureResult("RENDER_UNAVAILABLE"));
    Task<ScreenCaptureResult> CaptureAsync(McpDocumentGrant grant, Guid screenId, long revision, CancellationToken ct, string? theme = null, int width = 0, int height = 0);
    Task<ScreenCaptureResult> CaptureAsync(McpDocumentGrant grant, long revision, PreviewSession session,
        IReadOnlyDictionary<Guid, string?> values, CancellationToken ct, ScreenCaptureOverrides? runtimeOverrides = null,
        IReadOnlyList<OverlaySurfaceLayout>? overlaySurfaces = null)
        => Task.FromResult(new ScreenCaptureResult("RENDER_UNAVAILABLE"));
    Task<ScreenCaptureResult> CaptureAsync(McpDocumentGrant grant, long revision, PreviewSession session,
        IReadOnlyDictionary<Guid, string?> values, CancellationToken ct, ScreenCaptureOverrides? runtimeOverrides,
        IReadOnlyList<OverlaySurfaceLayout>? overlaySurfaces, DocumentPreviewData? isolated)
        => isolated is null ? CaptureAsync(grant, revision, session, values, ct, runtimeOverrides, overlaySurfaces)
            : Task.FromResult(new ScreenCaptureResult("RENDER_UNAVAILABLE"));
    Task<ScreenCaptureResult> CaptureWithOverridesAsync(McpDocumentGrant grant, Guid screenId, long revision,
        ScreenCaptureOverrides overrides, CancellationToken ct, string? theme = null, int width = 0, int height = 0)
        => Task.FromResult(new ScreenCaptureResult("RENDER_UNAVAILABLE"));
}

