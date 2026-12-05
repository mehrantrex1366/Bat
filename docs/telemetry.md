# OpenTelemetry in Bat.AspNetCore

Reference `Bat.AspNetCore` in the host project and register telemetry once before building the host. The extension works
with `WebApplication.CreateBuilder(args)` and `Host.CreateApplicationBuilder(args)`. Workers that reference `Bat.AspNetCore`
use the ASP.NET Core shared framework. For containers, use an ASP.NET Core runtime image for framework-dependent deployments.

```csharp
using Bat.AspNetCore;

var builder = WebApplication.CreateBuilder(args);
builder.AddBatOpenTelemetry();
```

Set a distinct service name and choose the proportion of new traces to sample in `appsettings.json`:

```json
{
  "Bat": {
    "Telemetry": {
      "ServiceName": "crm-api",
      "TraceSampleRatio": 0.1
    }
  }
}
```

- `ServiceName` falls back to `OTEL_SERVICE_NAME`, then the host application name. The host environment name is exported as
  `deployment.environment.name`. `OTEL_RESOURCE_ATTRIBUTES` can add resource attributes such as `service.version`.
- `TraceSampleRatio` ranges from `0` to `1` and applies to root traces. The sampler follows the parent's decision for child spans.
  Leave it unset to use the OpenTelemetry SDK's sampler settings. The optional `Action<BatTelemetryOptions>` overrides app configuration.
- The OTLP exporter sends traces, metrics and logs. Set `OTEL_EXPORTER_OTLP_ENDPOINT` to the collector address, for example
  `http://otel-collector:4318` inside Kubernetes or `http://localhost:4318` for a collector on the same Windows server. Set
  `OTEL_EXPORTER_OTLP_PROTOCOL=http/protobuf` for port 4318. For the standard gRPC receiver use `grpc` and port 4317.
- Set `Bat:Telemetry:EnableOtlpExporter` to `false` to supply your own exporters. The returned `OpenTelemetryBuilder` allows you
  to register custom `ActivitySource`s, meters and exporters. Pick one OTLP registration per host.
- Control exported `ILogger` categories and levels through `Logging:OpenTelemetry:LogLevel`. Logs emitted during a request
  or message handler carry its current trace and span identifiers. Use safe structured log values because the exporter forwards them.

| Component | Traces | Metrics |
|---|---|---|
| ASP.NET Core and HttpClient | Incoming requests and outgoing calls | Request duration and built-in HTTP metrics |
| SQL Server | SqlClient commands from EF Core, Dapper and direct SqlClient calls | `db.client.operation.duration` |
| RabbitMQ | Native publisher and subscriber spans from RabbitMQ.Client 7 | Bat publish and handler duration by operation and result |
| Cache | | `bat.cache.requests` for Bat memory and HybridCache hit/miss, plus `dotnet.cache.*` when MemoryCache statistics are enabled |
| .NET runtime | | `System.Runtime` metrics |

Call `AddBatCacheStatistics()` from `Bat.Cache.Redis` to enable the built-in MemoryCache statistics for HybridCache L1.
Redis command spans can be configured separately by applications that need that level of detail.

[OpenTelemetry .NET](https://opentelemetry.io/docs/languages/dotnet/) · [OTLP exporter settings](https://github.com/open-telemetry/opentelemetry-dotnet/blob/main/src/OpenTelemetry.Exporter.OpenTelemetryProtocol/README.md#configuration)
