using System.Text.Json.Serialization;

namespace FigVam.Domain.Documents;

// Positions are in normalized node-local coordinates. Control points are absolute
// in that same space, rather than dependent on a pixel size or an SVG parser.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PathPoint([property: JsonRequired] double X, [property: JsonRequired] double Y);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PathAnchor([property: JsonRequired] double X, [property: JsonRequired] double Y,
    PathPoint? Incoming = null, PathPoint? Outgoing = null, bool Smooth = false);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record NodePathValue([property: JsonRequired] bool Closed,
    [property: JsonRequired] IReadOnlyList<PathAnchor> Points) : NodePropertyValue
{
    public const int MaxPoints = 256;
    public const string ValidationHint = "Path requires 2–256 anchors (3–256 if closed), finite anchor coordinates in [0,1] and optional finite control coordinates in [-8,9]. Smooth anchors must have two opposed collinear control points.";

    public bool IsValid() => Points is not null && Points.Count >= (Closed ? 3 : 2) && Points.Count <= MaxPoints &&
        Points.All(p => p is not null && AnchorCoordinate(p.X) && AnchorCoordinate(p.Y) && Control(p.Incoming) && Control(p.Outgoing) && Smooth(p));

    public bool Equals(NodePathValue? other) => other is not null && Closed == other.Closed &&
        (ReferenceEquals(Points, other.Points) || Points is not null && other.Points is not null && Points.SequenceEqual(other.Points));

    public override int GetHashCode()
    {
        var hash = new HashCode(); hash.Add(Closed);
        if (Points is not null) foreach (var point in Points) hash.Add(point);
        return hash.ToHashCode();
    }

    private static bool AnchorCoordinate(double value) => double.IsFinite(value) && value >= 0 && value <= 1;
    private static bool ControlCoordinate(double value) => double.IsFinite(value) && value >= -8 && value <= 9;
    private static bool Control(PathPoint? p) => p is null || ControlCoordinate(p.X) && ControlCoordinate(p.Y);
    private static bool Smooth(PathAnchor p)
    {
        if (!p.Smooth) return true;
        if (p.Incoming is not { } a || p.Outgoing is not { } b) return false;
        var ax = a.X - p.X; var ay = a.Y - p.Y;
        var bx = b.X - p.X; var by = b.Y - p.Y;
        var product = Math.Sqrt((ax * ax + ay * ay) * (bx * bx + by * by));
        return product > 1e-12 && Math.Abs(ax * by - ay * bx) <= 1e-7 * product && ax * bx + ay * by < 0;
    }
}
