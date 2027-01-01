using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Extensions.Logging;

namespace Jellyferry.Core;

/// <summary>
/// Keeps Jellyferry's latest log messages for the status page. Jellyfin's own log holds signed links, so that is never shown.
/// </summary>
public sealed partial class LogBuffer
{
    private const int Capacity = 300;
    private const int MinSecretLength = 4;

    private readonly Func<IEnumerable<string>> _secrets;
    private readonly TimeProvider _time;
    private readonly Lock _lock = new();
    private readonly Queue<LogLine> _lines = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="LogBuffer"/> class.
    /// </summary>
    /// <param name="secrets">Reads the texts that may never be shown.</param>
    /// <param name="time">The clock.</param>
    public LogBuffer(Func<IEnumerable<string>> secrets, TimeProvider time)
    {
        _secrets = secrets;
        _time = time;
    }

    /// <summary>
    /// Lists the messages.
    /// </summary>
    /// <returns>The messages, newest first.</returns>
    public IReadOnlyList<LogLine> List()
    {
        lock (_lock)
        {
            return _lines.Reverse().ToList();
        }
    }

    /// <summary>
    /// Makes a logger that also keeps its messages here.
    /// </summary>
    /// <typeparam name="T">The class that logs.</typeparam>
    /// <param name="inner">The logger that writes to Jellyfin's log.</param>
    /// <returns>The logger.</returns>
    public ILogger<T> Wrap<T>(ILogger<T> inner) => new Recorder<T>(this, inner);

    /// <summary>
    /// Removes keys, addresses and links from a text.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <returns>The safe text.</returns>
    public string Redact(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        // Addresses first: a known host inside one would otherwise break it into pieces that no longer look like an address.
        text = Parameter().Replace(Address().Replace(text, "[address removed]"), "$1=[removed]");
        return _secrets().Where(s => s?.Length >= MinSecretLength).OrderByDescending(s => s.Length)
            .Aggregate(text, (t, s) => t.Replace(s, "[removed]", StringComparison.OrdinalIgnoreCase));
    }

    [GeneratedRegex(@"\b(?:[a-z][a-z0-9+.-]*://|magnet:)[^\s""'<>]+", RegexOptions.IgnoreCase)]
    private static partial Regex Address();

    [GeneratedRegex(@"\b(sig|api_?key|token|passkey|auth|key)=[^\s&""']+", RegexOptions.IgnoreCase)]
    private static partial Regex Parameter();

    private void Add(LogLevel level, string message, Exception? exception)
    {
        // The text of an exception can name an address that no pattern finds, so keep only its type.
        var line = new LogLine(_time.GetUtcNow(), level, Redact(message) + (exception is null ? string.Empty : $" ({exception.GetType().Name})"));
        lock (_lock)
        {
            _lines.Enqueue(line);
            if (_lines.Count > Capacity)
            {
                _lines.Dequeue();
            }
        }
    }

    private sealed class Recorder<T>(LogBuffer buffer, ILogger<T> inner) : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
            => inner.BeginScope(state);

        public bool IsEnabled(LogLevel logLevel) => logLevel is >= LogLevel.Information and < LogLevel.None || inner.IsEnabled(logLevel);

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            inner.Log(logLevel, eventId, state, exception, formatter);
            if (logLevel is >= LogLevel.Information and < LogLevel.None)
            {
                buffer.Add(logLevel, formatter(state, exception), exception);
            }
        }
    }
}
