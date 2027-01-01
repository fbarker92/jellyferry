using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace Jellyferry.Core.Library;

/// <summary>
/// Remembers which subtitle files next to the .strm files are Jellyferry's. Others are never touched.
/// </summary>
/// <param name="root">The managed folder.</param>
/// <param name="statePath">The file that remembers them.</param>
public sealed class SubtitleFolder(string root, string statePath)
{
    private readonly Lock _lock = new();
    private Dictionary<string, List<string>>? _files;

    /// <summary>
    /// Tells where a subtitle of a video goes.
    /// </summary>
    /// <param name="video">The relative path of the .strm file.</param>
    /// <param name="subtitles">The subtitles of the video.</param>
    /// <returns>The relative path for each subtitle. Jellyfin reads the language from it.</returns>
    public static IReadOnlyList<(SubtitleFile Subtitle, string Path)> GetPaths(string video, IReadOnlyList<SubtitleFile> subtitles)
    {
        ArgumentNullException.ThrowIfNull(video);
        ArgumentNullException.ThrowIfNull(subtitles);
        var stem = video[..^".strm".Length];
        var used = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        return subtitles.Select(s =>
        {
            var flags = (s.Language is null ? string.Empty : "." + s.Language) + (s.IsForced ? ".forced" : string.Empty) + (s.IsForDeaf ? ".sdh" : string.Empty);
            var extension = System.IO.Path.GetExtension(s.File.Path).ToLowerInvariant();
            var number = used[flags + extension] = used.GetValueOrDefault(flags + extension) + 1;
            return (s, stem + (number == 1 ? string.Empty : FormattableString.Invariant($".{number}")) + flags + extension);
        }).ToList();
    }

    /// <summary>
    /// Tells whether a file is there, no matter whose it is.
    /// </summary>
    /// <param name="path">The relative path.</param>
    /// <returns>Whether it is.</returns>
    public bool Exists(string path) => File.Exists(GetFullPath(path));

    /// <summary>
    /// Writes a subtitle file, if the video is still there and nobody else has put one in its place.
    /// </summary>
    /// <param name="video">The relative path of the .strm file.</param>
    /// <param name="path">The relative path of the subtitle file.</param>
    /// <param name="content">The contents.</param>
    /// <returns>Whether it was written.</returns>
    public bool Write(string video, string path, byte[] content)
    {
        lock (_lock)
        {
            if (Exists(path) || !Exists(video))
            {
                return false;
            }

            // Remembered first, so a crash cannot leave a file that nobody removes.
            var files = Load();
            if (!files.TryGetValue(video, out var own))
            {
                files[video] = own = [];
            }

            if (!own.Contains(path))
            {
                own.Add(path);
                Save();
            }

            File.WriteAllBytes(GetFullPath(path) + ".tmp", content);
            File.Move(GetFullPath(path) + ".tmp", GetFullPath(path));
            return true;
        }
    }

    /// <summary>
    /// Deletes the subtitle files of a video.
    /// </summary>
    /// <param name="video">The relative path of the .strm file.</param>
    public void Delete(string video)
    {
        lock (_lock)
        {
            if (Load().Remove(video, out var own))
            {
                own.Where(Exists).ToList().ForEach(p => File.Delete(GetFullPath(p)));
                Save();
            }
        }
    }

    private string GetFullPath(string path) => Path.Combine(root, path);

    private Dictionary<string, List<string>> Load()
    {
        if (_files is null)
        {
            try
            {
                _files = File.Exists(statePath) ? JsonSerializer.Deserialize<Dictionary<string, List<string>>>(File.ReadAllBytes(statePath)) : null;
            }
            catch (JsonException)
            {
                // The files stay where they are, as if somebody else had put them there.
            }

            _files ??= [];
        }

        return _files;
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(statePath)!);
        File.WriteAllBytes(statePath + ".tmp", JsonSerializer.SerializeToUtf8Bytes(_files));
        File.Move(statePath + ".tmp", statePath, true);
    }
}
