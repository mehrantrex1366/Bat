namespace Bat.AspNetCore;

public sealed class BatTelemetryOptions
{
    /// <summary>Overrides OTEL_SERVICE_NAME and the host application name.</summary>
    public string ServiceName { get; set; }

    /// <summary>Sample ratio for root traces, from 0 to 1. Null uses the OpenTelemetry SDK configuration.</summary>
    public double? TraceSampleRatio { get; set; }

    /// <summary>Exports traces, metrics and logs using the standard OTEL_EXPORTER_OTLP_* settings.</summary>
    public bool EnableOtlpExporter { get; set; } = true;
}
