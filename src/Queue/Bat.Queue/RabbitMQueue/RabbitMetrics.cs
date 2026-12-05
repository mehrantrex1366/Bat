using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Bat.Queue;

internal static class RabbitMetrics
{
    private static readonly Meter _meter = new("Bat.Queue", typeof(RabbitMetrics).Assembly.GetName().Version?.ToString());
    private static readonly Histogram<double> _duration = _meter.CreateHistogram<double>(
        "bat.queue.rabbitmq.operation.duration", "s", "Time spent publishing or handling a RabbitMQ message.");

    internal static long? Start() => _duration.Enabled ? Stopwatch.GetTimestamp() : null;

    internal static void Record(long? start, string operation, bool succeeded)
    {
        if (start is long timestamp)
            _duration.Record(Stopwatch.GetElapsedTime(timestamp).TotalSeconds,
                new KeyValuePair<string, object>("bat.queue.operation", operation),
                new KeyValuePair<string, object>("bat.queue.result", succeeded ? "success" : "error"));
    }
}
