using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using Bat.AspNetCore;
using Bat.Queue;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using RabbitMQ.Client;

namespace Bat.Regression.Tests;

[CollectionDefinition(nameof(TelemetryTests), DisableParallelization = true)]
public class TelemetryTestCollection;

[Collection(nameof(TelemetryTests))]
public class TelemetryTests
{
    public static bool SqlServerConfigured => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BAT_TEST_SQLSERVER"));
    public static bool RabbitMqConfigured => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BAT_TEST_RABBITMQ"));

    [Fact]
    public async Task SharedRegistration_CollectsHttpTracesMetricsAndCorrelatedLogs()
    {
        var ct = TestContext.Current.CancellationToken;
        var spans = new List<Activity>();
        var logs = new List<LogRecord>();
        var metrics = new List<MetricSnapshot>();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "TelemetryTest" });
        builder.Configuration["OTEL_SERVICE_NAME"] = "fallback-service";
        builder.Configuration["Bat:Telemetry:ServiceName"] = "bat-telemetry-test";
        builder.Configuration["Bat:Telemetry:EnableOtlpExporter"] = "false";
        builder.Logging.ClearProviders();
        builder.AddBatOpenTelemetry(options => options.TraceSampleRatio = 1)
            .WithTracing(tracing => tracing.AddInMemoryExporter(spans))
            .WithMetrics(meter => meter.AddInMemoryExporter(metrics))
            .WithLogging(logging => logging.AddInMemoryExporter(logs));

        await using var app = builder.Build();
        app.Urls.Add("http://127.0.0.1:0");
        app.MapGet("/telemetry", (ILogger<TelemetryTests> logger) =>
        {
            logger.LogInformation("Telemetry test log");
            BatCacheMetrics.RecordRequest("telemetry-test", hit: true);
            return Results.Ok();
        });

        await app.StartAsync(ct);
        using var client = new HttpClient();
        using var response = await client.GetAsync($"{app.Urls.Single()}/telemetry", ct);
        response.EnsureSuccessStatusCode();
        await app.StopAsync(ct);

        var tracer = app.Services.GetRequiredService<TracerProvider>();
        Assert.True(tracer.ForceFlush());
        var server = Assert.Single(spans, span => span.Kind == ActivityKind.Server && Equals(span.GetTagItem("http.route"), "/telemetry"));
        var outgoing = Assert.Single(spans, span => span.Kind == ActivityKind.Client && span.TraceId == server.TraceId);
        Assert.Equal(outgoing.SpanId, server.ParentSpanId);
        Assert.Contains(logs, log => log.CategoryName == typeof(TelemetryTests).FullName && log.TraceId == server.TraceId && log.SpanId == server.SpanId);
        var resource = tracer.GetResource();
        Assert.Contains(resource.Attributes, tag => tag.Key == "service.name" && Equals(tag.Value, "bat-telemetry-test"));
        Assert.Contains(resource.Attributes, tag => tag.Key == "deployment.environment.name" && Equals(tag.Value, "TelemetryTest"));

        Assert.True(app.Services.GetRequiredService<MeterProvider>().ForceFlush());
        Assert.Contains(metrics, metric => metric.Name == "http.server.request.duration");
        Assert.Contains(metrics, metric => metric.Name == "http.client.request.duration");
        Assert.Contains(metrics, metric => metric.Name == BatCacheMetrics.RequestsInstrumentName);
    }

    [Theory]
    [InlineData(-0.1)]
    [InlineData(1.1)]
    [InlineData(double.NaN)]
    public void Registration_RejectsInvalidSamplingRatios(double ratio)
    {
        var builder = Host.CreateApplicationBuilder();
        Assert.Throws<ArgumentOutOfRangeException>("TraceSampleRatio",
            () => builder.AddBatOpenTelemetry(options => options.TraceSampleRatio = ratio));
    }

    [Fact]
    public async Task ZeroSampling_DropsRootTracesButHonorsSampledParent()
    {
        var ct = TestContext.Current.CancellationToken;
        using var source = new ActivitySource("Bat.Tests.Telemetry.Sampling");
        var spans = new List<Activity>();
        var builder = Host.CreateApplicationBuilder();
        builder.AddBatOpenTelemetry(options =>
        {
            options.EnableOtlpExporter = false;
            options.TraceSampleRatio = 0;
        }).WithTracing(tracing => tracing.AddSource(source.Name).AddInMemoryExporter(spans));
        using var host = builder.Build();
        await host.StartAsync(ct);

        using (source.StartActivity("root", ActivityKind.Internal, default(ActivityContext))) { }
        var parent = new ActivityContext(ActivityTraceId.CreateRandom(), ActivitySpanId.CreateRandom(), ActivityTraceFlags.Recorded, isRemote: true);
        using (source.StartActivity("child", ActivityKind.Internal, parent)) { }

        var span = Assert.Single(spans);
        Assert.Equal("child", span.DisplayName);
        Assert.Equal(parent.TraceId, span.TraceId);
    }

    [Fact]
    public async Task OtlpExporter_SendsTracesMetricsAndLogsToConfiguredEndpoint()
    {
        var ct = TestContext.Current.CancellationToken;
        var payloads = new ConcurrentDictionary<string, ConcurrentQueue<string>>();
        var listener = WebApplication.CreateBuilder();
        listener.Logging.ClearProviders();
        await using var collector = listener.Build();
        collector.Urls.Add("http://127.0.0.1:0");
        collector.MapPost("/v1/{signal}", async (string signal, HttpRequest request) =>
        {
            using var contents = new MemoryStream();
            await request.Body.CopyToAsync(contents, request.HttpContext.RequestAborted);
            payloads.GetOrAdd(signal, _ => new()).Enqueue(Encoding.UTF8.GetString(contents.ToArray()));
            return Results.Bytes([], "application/x-protobuf");
        });
        await collector.StartAsync(ct);

        using var source = new ActivitySource("Bat.Tests.Telemetry.Export");
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"] = collector.Urls.Single();
        builder.Configuration["OTEL_EXPORTER_OTLP_PROTOCOL"] = "http/protobuf";
        foreach (var signal in new[] { "traces", "metrics", "logs" })
        {
            var key = $"OTEL_EXPORTER_OTLP_{signal.ToUpperInvariant()}";
            builder.Configuration[$"{key}_ENDPOINT"] = $"{collector.Urls.Single()}/v1/{signal}";
            builder.Configuration[$"{key}_PROTOCOL"] = "http/protobuf";
            builder.Configuration[$"{key}_COMPRESSION"] = "none";
            builder.Configuration[$"{key}_HEADERS"] = "";
        }
        builder.AddBatOpenTelemetry(options =>
        {
            options.ServiceName = "bat-otlp-test";
            options.TraceSampleRatio = 1;
        }).WithTracing(tracing => tracing.AddSource(source.Name));

        using (var host = builder.Build())
        {
            await host.StartAsync(ct);
            using (source.StartActivity("bat-export-span"))
            {
                host.Services.GetRequiredService<ILogger<TelemetryTests>>().LogInformation("bat-export-log");
                BatCacheMetrics.RecordRequest("telemetry-export-test", hit: false);
            }
            await host.StopAsync(ct);
        }

        Assert.Contains(payloads["traces"], body => body.Contains("bat-export-span") && body.Contains("bat-otlp-test"));
        Assert.Contains(payloads["metrics"], body => body.Contains(BatCacheMetrics.RequestsInstrumentName) && body.Contains("telemetry-export-test"));
        Assert.Contains(payloads["logs"], body => body.Contains("bat-export-log") && body.Contains("bat-otlp-test"));
    }

    [Fact(Skip = "Set BAT_TEST_SQLSERVER to run the SQL Server telemetry test.", SkipUnless = nameof(SqlServerConfigured))]
    public async Task SqlServer_ExportsCommandTraceAndDuration()
    {
        var ct = TestContext.Current.CancellationToken;
        var spans = new List<Activity>();
        var metrics = new List<MetricSnapshot>();
        var builder = Host.CreateApplicationBuilder();
        builder.AddBatOpenTelemetry(ConfigureLocalTelemetry)
            .WithTracing(tracing => tracing.AddInMemoryExporter(spans))
            .WithMetrics(meter => meter.AddInMemoryExporter(metrics));
        using var host = builder.Build();
        await host.StartAsync(ct);

        await using var connection = new SqlConnection(Environment.GetEnvironmentVariable("BAT_TEST_SQLSERVER"));
        await connection.OpenAsync(ct);
        using var command = new SqlCommand("SELECT 1", connection);
        Assert.Equal(1, await command.ExecuteScalarAsync(ct));

        Assert.True(host.Services.GetRequiredService<TracerProvider>().ForceFlush());
        Assert.Contains(spans, span => span.Kind == ActivityKind.Client && Equals(span.GetTagItem("db.system.name"), "microsoft.sql_server"));
        Assert.True(host.Services.GetRequiredService<MeterProvider>().ForceFlush());
        Assert.Contains(metrics, metric => metric.Name == "db.client.operation.duration");
    }

    [Fact(Skip = "Set BAT_TEST_RABBITMQ to run the RabbitMQ telemetry test.", SkipUnless = nameof(RabbitMqConfigured))]
    public async Task RabbitMq_ExportsRelatedPublisherAndSubscriberTracesAndMetrics()
    {
        var ct = TestContext.Current.CancellationToken;
        var spans = new List<Activity>();
        var metrics = new List<MetricSnapshot>();
        var builder = Host.CreateApplicationBuilder();
        builder.AddBatOpenTelemetry(ConfigureLocalTelemetry)
            .WithTracing(tracing => tracing.AddInMemoryExporter(spans))
            .WithMetrics(meter => meter.AddInMemoryExporter(metrics));
        using var host = builder.Build();
        await host.StartAsync(ct);

        var factory = new ConnectionFactory { Uri = new Uri(Environment.GetEnvironmentVariable("BAT_TEST_RABBITMQ")) };
        var service = new RabbitService(Options.Create(new RabbitConfiguration()));
        await using var connection = await factory.CreateConnectionAsync(ct);
        await using var producer = new RabbitProducer(service);
        var queue = $"bat-telemetry-{Guid.NewGuid():N}";
        var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using (var consumer = new RabbitConsumer(service))
        {
            await consumer.Subscribe(await factory.CreateConnectionAsync(ct), (text, _) => received.TrySetResult(text),
                queueName: queue, exchangeName: queue, autoDelete: true);
            await producer.Publish<string, BasicProperties>(connection, "sent", exchangeName: queue, mandatory: true);
            Assert.Equal("\"sent\"", await received.Task.WaitAsync(TimeSpan.FromSeconds(10), ct));
        }

        Assert.True(host.Services.GetRequiredService<TracerProvider>().ForceFlush());
        var publisher = Assert.Single(spans, span => span.Source.Name == "RabbitMQ.Client.Publisher");
        var subscriber = Assert.Single(spans, span => span.Source.Name == "RabbitMQ.Client.Subscriber");
        Assert.True((subscriber.TraceId == publisher.TraceId && subscriber.ParentSpanId == publisher.SpanId) ||
            subscriber.Links.Any(link => link.Context.TraceId == publisher.TraceId && link.Context.SpanId == publisher.SpanId));
        Assert.True(host.Services.GetRequiredService<MeterProvider>().ForceFlush());
        var duration = Assert.Single(metrics, metric => metric.Name == "bat.queue.rabbitmq.operation.duration");
        var operations = new List<string>();
        foreach (var point in duration.MetricPoints)
        {
            Assert.Equal(1, point.GetHistogramCount());
            foreach (var tag in point.Tags)
            {
                if (tag.Key == "bat.queue.operation")
                    operations.Add((string)tag.Value);
                if (tag.Key == "bat.queue.result")
                    Assert.Equal("success", tag.Value);
            }
        }
        Assert.Equal(new[] { "process", "publish" }, operations.Order());
    }

    private static void ConfigureLocalTelemetry(BatTelemetryOptions options)
    {
        options.EnableOtlpExporter = false;
        options.TraceSampleRatio = 1;
    }
}
