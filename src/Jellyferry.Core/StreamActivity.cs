using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Jellyferry.Core;

/// <summary>
/// Counts what the relay sends, per file. One viewer opens many connections after each other.
/// </summary>
public sealed class StreamActivity
{
    private static readonly TimeSpan _memory = TimeSpan.FromMinutes(10);

    private readonly TimeProvider _time;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, Counter> _files = new(StringComparer.Ordinal);

    /// <summary>
    /// Initializes a new instance of the <see cref="StreamActivity"/> class.
    /// </summary>
    /// <param name="time">The clock.</param>
    public StreamActivity(TimeProvider time) => _time = time;

    /// <summary>
    /// Lists the files that were used in the last minutes.
    /// </summary>
    /// <returns>The files, the latest first.</returns>
    public IReadOnlyList<FileActivity> List()
    {
        lock (_lock)
        {
            RemoveOld();
            return _files.Select(f => new FileActivity(f.Key, f.Value.Connections, Interlocked.Read(ref f.Value.Bytes), f.Value.Interruptions, f.Value.LastUsed))
                .OrderByDescending(f => f.LastUsed)
                .ToList();
        }
    }

    /// <summary>
    /// Counts a new connection.
    /// </summary>
    /// <param name="fileId">The file ID.</param>
    /// <returns>The connection. Dispose it when it closes.</returns>
    internal Connection Open(string fileId)
    {
        lock (_lock)
        {
            RemoveOld();
            if (!_files.TryGetValue(fileId, out var counter))
            {
                _files[fileId] = counter = new Counter();
            }

            counter.Connections++;
            counter.LastUsed = _time.GetUtcNow();
            return new Connection(this, counter);
        }
    }

    private void RemoveOld()
    {
        var start = _time.GetUtcNow() - _memory;
        foreach (var id in _files.Where(f => f.Value.Connections == 0 && f.Value.LastUsed < start).Select(f => f.Key).ToList())
        {
            _files.Remove(id);
        }
    }

    /// <summary>
    /// One open connection.
    /// </summary>
    internal sealed class Connection(StreamActivity owner, Counter counter) : IDisposable
    {
        /// <summary>
        /// Counts bytes that were sent.
        /// </summary>
        /// <param name="count">The number of bytes.</param>
        public void AddBytes(int count) => Interlocked.Add(ref counter.Bytes, count);

        /// <summary>
        /// Counts a break that the relay repairs.
        /// </summary>
        public void AddInterruption() => Interlocked.Increment(ref counter.Interruptions);

        /// <inheritdoc />
        public void Dispose()
        {
            lock (owner._lock)
            {
                counter.Connections--;
                counter.LastUsed = owner._time.GetUtcNow();
            }
        }
    }

    /// <summary>
    /// The numbers of one file.
    /// </summary>
    internal sealed class Counter
    {
#pragma warning disable SA1401 // Interlocked needs fields.
        /// <summary>The bytes sent.</summary>
        internal long Bytes;

        /// <summary>The breaks.</summary>
        internal int Interruptions;
#pragma warning restore SA1401

        /// <summary>Gets or sets the open connections.</summary>
        public int Connections { get; set; }

        /// <summary>Gets or sets when a connection was last opened or closed.</summary>
        public DateTimeOffset LastUsed { get; set; }
    }
}
