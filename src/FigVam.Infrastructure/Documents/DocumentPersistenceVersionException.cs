namespace FigVam.Infrastructure.Documents;

/// <summary>A persisted format is not supported by this application version.</summary>
public sealed class DocumentPersistenceVersionException(string code, long actual, long expected)
    : Exception($"{code}: found version {actual}; expected {expected}.")
{
    public string Code { get; } = code;
    public long ActualVersion { get; } = actual;
    public long ExpectedVersion { get; } = expected;
}
