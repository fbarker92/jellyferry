using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Microsoft.Extensions.Logging;

namespace Jellyferry.Core.Browse;

/// <summary>
/// Counts what each user added in the last 24 hours. Survives a restart.
/// </summary>
public sealed class AddLimiter
{
    private static readonly TimeSpan _window = TimeSpan.FromHours(24);

    private readonly string _statePath;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Lock _lock = new();
    private Dictionary<Guid, List<DateTimeOffset>>? _used;

    /// <summary>
    /// Initializes a new instance of the <see cref="AddLimiter"/> class.
    /// </summary>
    /// <param name="statePath">The file that remembers the additions.</param>
    /// <param name="time">The clock.</param>
    /// <param name="logger">The logger.</param>
    public AddLimiter(string statePath, TimeProvider time, ILogger logger)
    {
        _statePath = statePath;
        _time = time;
        _logger = logger;
    }

    /// <summary>
    /// Finds how many additions a user has left.
    /// </summary>
    /// <param name="user">The user.</param>
    /// <param name="limit">The most additions in 24 hours.</param>
    /// <returns>The number left, and if that is none, when the next one is possible.</returns>
    public (int Left, DateTimeOffset? Next) GetLeft(Guid user, int limit)
    {
        lock (_lock)
        {
            var used = GetUsed(user);

            // After the limit was lowered, several have to expire before the next one.
            return used.Count < limit ? (limit - used.Count, null) : (0, limit > 0 ? used[used.Count - limit] + _window : null);
        }
    }

    /// <summary>
    /// Takes one addition, before it is made, so that several at once cannot pass the limit.
    /// </summary>
    /// <param name="user">The user.</param>
    /// <param name="limit">The most additions in 24 hours.</param>
    /// <returns>The time to give back if nothing was added, or null if none was left.</returns>
    public DateTimeOffset? TryTake(Guid user, int limit)
    {
        lock (_lock)
        {
            var used = GetUsed(user);
            if (used.Count >= limit)
            {
                return null;
            }

            var now = _time.GetUtcNow();
            used.Add(now);
            Save();
            return now;
        }
    }

    /// <summary>
    /// Gives back an addition that did not happen.
    /// </summary>
    /// <param name="user">The user.</param>
    /// <param name="taken">What <see cref="TryTake"/> returned.</param>
    public void GiveBack(Guid user, DateTimeOffset taken)
    {
        lock (_lock)
        {
            if (GetUsed(user).Remove(taken))
            {
                Save();
            }
        }
    }

    private List<DateTimeOffset> GetUsed(Guid user)
    {
        if (_used is null)
        {
            try
            {
                _used = File.Exists(_statePath) ? JsonSerializer.Deserialize<Dictionary<Guid, List<DateTimeOffset>>>(File.ReadAllBytes(_statePath)) ?? [] : [];
            }
            catch (JsonException)
            {
                _logger.LogWarning("The count of added titles per user is damaged, so it starts again at zero");
                _used = [];
            }
        }

        if (!_used.TryGetValue(user, out var used))
        {
            _used[user] = used = [];
        }

        var start = _time.GetUtcNow() - _window;
        used.RemoveAll(t => t <= start);
        return used;
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_statePath)!);
        File.WriteAllBytes(_statePath + ".tmp", JsonSerializer.SerializeToUtf8Bytes(_used!.Where(u => u.Value.Count > 0).ToDictionary(u => u.Key, u => u.Value)));
        File.Move(_statePath + ".tmp", _statePath, true);
    }
}
