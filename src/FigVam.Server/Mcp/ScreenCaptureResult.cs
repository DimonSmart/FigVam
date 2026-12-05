using FigVam.Application.Documents;
using FigVam.Domain.Components;
using FigVam.Domain.Documents;

namespace FigVam.Server.Mcp;

public sealed record ScreenCaptureResult(string Code, byte[]? Png = null, int Width = 0, int Height = 0, string? Theme = null, SemanticStateDiagnostic? StateDiagnostic = null)
{
    public const int MaxPngBytes = DocumentAssetValidator.MaxAssetBytes;

    public static ScreenCaptureResult FromPng(byte[] bytes)
    {
        if (bytes.Length > MaxPngBytes) return new("IMAGE_TOO_LARGE");
        var image = SafeRasterImage.InspectCapture(bytes);
        return image is null ? new("CAPTURE_FAILED") : new("OK", bytes, image.Width, image.Height);
    }
}

public sealed record ScreenCaptureOverrides(
    IReadOnlyDictionary<Guid, double>? NumericValues = null,
    IReadOnlyDictionary<Guid, ControlVisualState>? ControlPartStates = null,
    IReadOnlyDictionary<Guid, Guid?>? TabSelections = null,
    IReadOnlyDictionary<Guid, ControlVisualState>? TabHeaderStates = null,
    IReadOnlyList<ControlPartStateOverride>? PartStates = null);

public interface IScreenCaptureService
{
    Task<ScreenCaptureResult> CaptureAsync(McpDocumentGrant grant, Guid screenId, long revision, CancellationToken ct, string? theme = null, int width = 0, int height = 0);
    Task<ScreenCaptureResult> CaptureWithOverridesAsync(McpDocumentGrant grant, Guid screenId, long revision,
        ScreenCaptureOverrides overrides, CancellationToken ct, string? theme = null, int width = 0, int height = 0)
        => Task.FromResult(new ScreenCaptureResult("RENDER_UNAVAILABLE"));
}

