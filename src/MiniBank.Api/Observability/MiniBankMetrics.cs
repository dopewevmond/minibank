using System.Diagnostics.Metrics;

namespace MiniBank.Api.Observability;

public sealed class MiniBankMetrics
{
    public const string MeterName = "MiniBank.Api";

    private readonly Counter<long> _transfersCompleted;
    private readonly Counter<long> _transfersFailed;
    private readonly Histogram<double> _transferProcessingDurationMs;

    public MiniBankMetrics(IMeterFactory meterFactory)
    {
        var meter = meterFactory.Create(MeterName, "1.0.0");

        _transfersCompleted = meter.CreateCounter<long>(
            name: "minibank.transfers.completed",
            unit: "{transfer}",
            description: "Total number of transfers settled successfully.");

        _transfersFailed = meter.CreateCounter<long>(
            name: "minibank.transfers.failed",
            unit: "{transfer}",
            description: "Total number of transfers marked FAILED due to business rules.");

        _transferProcessingDurationMs = meter.CreateHistogram<double>(
            name: "minibank.transfers.processing_duration",
            unit: "ms",
            description: "Time spent processing a transfer message in milliseconds.");
    }

    public void RecordTransferCompleted(string currency, double elapsedMs)
    {
        _transfersCompleted.Add(1, new KeyValuePair<string, object?>("currency", currency));
        _transferProcessingDurationMs.Record(
            elapsedMs,
            new KeyValuePair<string, object?>("status", "COMPLETED"),
            new KeyValuePair<string, object?>("currency", currency));
    }

    public void RecordTransferFailed(string currency, string errorCode, double elapsedMs)
    {
        _transfersFailed.Add(
            1,
            new KeyValuePair<string, object?>("currency", currency),
            new KeyValuePair<string, object?>("error_code", errorCode));
        _transferProcessingDurationMs.Record(
            elapsedMs,
            new KeyValuePair<string, object?>("status", "FAILED"),
            new KeyValuePair<string, object?>("currency", currency));
    }
}
