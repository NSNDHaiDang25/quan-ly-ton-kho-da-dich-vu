using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Console;

namespace InventorySystem.OrderService.Tests.Fakes;

/// <summary>
/// Logger provider ghi lại log bằng chính formatter JSON của console (với cấu hình thật của Order Service), thay vì đọc stdout:
/// mỗi phần tử trong <see cref="Lines"/> là nguyên văn những gì console in ra cho một dòng log khi FormatterName = json.
/// </summary>
public sealed class JsonLogCapture(ConsoleFormatter formatter) : ILoggerProvider, ISupportExternalScope
{
    private IExternalScopeProvider? _scopes;

    public ConcurrentQueue<string> Lines { get; } = new();

    public void SetScopeProvider(IExternalScopeProvider scopeProvider) => _scopes = scopeProvider;

    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

    public void Dispose()
    {
    }

    /// <summary>Giá trị của một trường trong các logging scope của dòng log (null nếu không scope nào có).</summary>
    public static string? ScopeValue(JsonNode entry, string field)
        => entry["Scopes"]?.AsArray()
            .OfType<JsonObject>()
            .Select(scope => scope[field])
            .FirstOrDefault(value => value is not null)?
            .ToString();

    private sealed class Logger(JsonLogCapture owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
            => owner._scopes?.Push(state);

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            using var writer = new StringWriter();
            var entry = new LogEntry<TState>(logLevel, category, eventId, state, exception, formatter);
            owner.Write(in entry, writer);
        }
    }

    private void Write<TState>(in LogEntry<TState> entry, StringWriter writer)
    {
        formatter.Write(in entry, _scopes, writer);
        var text = writer.ToString();
        if (text.Length > 0)
        {
            Lines.Enqueue(text);
        }
    }
}
