using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Bat.AspNetCore;

public static class BatTelemetryExtensions
{
    /// <summary>Registers the shared OpenTelemetry configuration for an ASP.NET Core or Worker host.</summary>
    public static OpenTelemetryBuilder AddBatOpenTelemetry(this IHostApplicationBuilder builder,
        Action<BatTelemetryOptions> configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        var options = new BatTelemetryOptions();
        builder.Configuration.GetSection("Bat:Telemetry").Bind(options);
        configure?.Invoke(options);

        var ratio = options.TraceSampleRatio;
        if (ratio is double sampleRatio && (!double.IsFinite(sampleRatio) || sampleRatio is < 0 or > 1))
            throw new ArgumentOutOfRangeException(nameof(options.TraceSampleRatio), "The trace sample ratio must be between 0 and 1.");

        var serviceName = options.ServiceName?.Trim();
        if (string.IsNullOrEmpty(serviceName))
            serviceName = builder.Configuration["OTEL_SERVICE_NAME"]?.Trim();
        if (string.IsNullOrEmpty(serviceName))
            serviceName = builder.Environment.ApplicationName;

        var environmentName = builder.Environment.EnvironmentName;
        var telemetry = builder.Services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(serviceName)
                .AddAttributes([new("deployment.environment.name", environmentName)]))
            .WithTracing(tracing =>
            {
                tracing.AddAspNetCoreInstrumentation()
                    .AddHttpClientInstrumentation()
                    .AddSqlClientInstrumentation()
                    .AddSource("RabbitMQ.Client.Publisher", "RabbitMQ.Client.Subscriber");

                if (ratio is double probability)
                    tracing.SetSampler(new ParentBasedSampler(new TraceIdRatioBasedSampler(probability)));
            })
            .WithMetrics(metrics => metrics.AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddSqlClientInstrumentation()
                .AddMeter(BatCacheMetrics.MeterName, "Bat.Queue", "Microsoft.Extensions.Caching.Memory.MemoryCache", "System.Runtime"))
            .WithLogging();

        if (options.EnableOtlpExporter)
            telemetry.UseOtlpExporter();

        return telemetry;
    }
}
