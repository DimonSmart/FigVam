using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace FigVam.Domain.Documents;

public static class DocumentMutationMetrics
{
    public const string MeterName = "FigVam.DocumentMutations";
    private static readonly Meter Meter = new(MeterName);
    private static readonly Counter<long> Recoveries = Meter.CreateCounter<long>("document.recoveries");
    private static readonly Counter<long> Validations = Meter.CreateCounter<long>("document.full_validations");
    private static readonly Counter<long> Patches = Meter.CreateCounter<long>("document.patch_calculations");
    private static readonly Histogram<double> Transactions = Meter.CreateHistogram<double>("document.transaction_ms", "ms");

    public static void Recovery() => Recoveries.Add(1);
    public static void FullValidation() => Validations.Add(1);
    public static void PatchCalculation() => Patches.Add(1);
    public static void TransactionCompleted(long started) => Transactions.Record(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
}
