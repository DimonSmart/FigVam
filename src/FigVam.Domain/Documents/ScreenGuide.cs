namespace FigVam.Domain.Documents;

// Axis is the coordinate being constrained: x = vertical, y = horizontal.
public sealed record ScreenGuide(Guid Id, string Axis, double Position)
{
    public const int MaxCount = 128;
    public static bool IsValid(ScreenGuide? guide) => guide is not null && guide.Id != Guid.Empty &&
        guide.Axis is "x" or "y" && double.IsFinite(guide.Position) && guide.Position >= 0;
}
