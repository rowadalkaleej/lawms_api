using System.Collections.Concurrent;
using Serilog.Core;
using Serilog.Events;

namespace LAWMS.IntegrationTests.Infrastructure;

/// <summary>Captures every rendered log line so tests can prove no token is ever logged (R6).</summary>
public sealed class LogCollector : ILogEventSink
{
    private readonly ConcurrentQueue<string> _lines = new();

    public void Emit(LogEvent logEvent)
    {
        using var writer = new StringWriter();
        logEvent.RenderMessage(writer);
        foreach (var property in logEvent.Properties)
            writer.Write($" {property.Key}={property.Value}");
        if (logEvent.Exception is not null)
            writer.Write(" " + logEvent.Exception);
        _lines.Enqueue(writer.ToString());
    }

    public IReadOnlyCollection<string> Lines => _lines.ToArray();
}
