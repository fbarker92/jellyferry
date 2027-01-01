using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Jellyferry.Core.Library;

/// <summary>
/// The folder of .strm files that sync manages. Files that do not point at the relay are never touched.
/// </summary>
public sealed partial class LibraryFolder
{
    private const string NoteName = "About this folder.txt";
    private const string Note = "Jellyferry manages this folder. Keep this file: Jellyfin does not notice when the last title leaves an empty folder.";

    private readonly string _root;
    private readonly SubtitleFolder? _subtitles;

    /// <summary>
    /// Initializes a new instance of the <see cref="LibraryFolder"/> class.
    /// </summary>
    /// <param name="root">The managed folder.</param>
    /// <param name="subtitles">Knows the subtitle files, which go along with their videos.</param>
    public LibraryFolder(string root, SubtitleFolder? subtitles = null)
    {
        _root = root;
        _subtitles = subtitles;
    }

    /// <summary>
    /// Reads the relay files that are there now.
    /// </summary>
    /// <returns>The file ID and contents for each relative path.</returns>
    public IReadOnlyDictionary<string, (string FileId, string Content)> Read()
    {
        var result = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
        if (!Directory.Exists(_root))
        {
            return result;
        }

        foreach (var path in Directory.EnumerateFiles(_root, "*.strm", SearchOption.AllDirectories))
        {
            var content = File.ReadAllText(path);
            if (RelayUrl().Match(content) is { Success: true } match)
            {
                result[Path.GetRelativePath(_root, path).Replace('\\', '/')] = (match.Groups[1].Value, content);
            }
        }

        return result;
    }

    /// <summary>
    /// Writes one file, replacing any older version in a single step.
    /// </summary>
    /// <param name="path">The relative path.</param>
    /// <param name="content">The contents.</param>
    public void Write(string path, string content)
    {
        var target = GetFullPath(path);

        // Another release can need other subtitles. The next play fetches them.
        _subtitles?.Delete(path);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target + ".tmp", content);
        File.Move(target + ".tmp", target, true);
    }

    /// <summary>
    /// Deletes one file, and its folders if nothing else is in them.
    /// </summary>
    /// <param name="path">The relative path.</param>
    public void Delete(string path)
    {
        var target = GetFullPath(path);
        File.Delete(target);
        _subtitles?.Delete(path);
        var folder = Path.GetDirectoryName(target)!;

        // Keep the top folders, because Jellyfin libraries point at them.
        while (Path.GetRelativePath(_root, folder).Replace('\\', '/').Contains('/', StringComparison.Ordinal)
            && !Directory.EnumerateFileSystemEntries(folder).Any())
        {
            Directory.Delete(folder);
            folder = Path.GetDirectoryName(folder)!;
        }
    }

    /// <summary>
    /// Creates the top folders, so they can be added to Jellyfin before the first sync ends.
    /// </summary>
    /// <param name="owners">The users who have folders of their own.</param>
    public void CreateTopFolders(IReadOnlyList<LibraryOwner>? owners = null)
    {
        foreach (var folder in LibraryPlan.ListTopFolders(owners ?? []))
        {
            Directory.CreateDirectory(Path.Combine(_root, folder));

            // Jellyfin skips a library folder that is empty, so the last title would stay in it for ever.
            var note = Path.Combine(_root, folder, NoteName);
            if (!File.Exists(note))
            {
                File.WriteAllText(note, Note);
            }
        }
    }

    /// <summary>
    /// Gets the full path of a file or folder in the library.
    /// </summary>
    /// <param name="path">The relative path.</param>
    /// <returns>The full path.</returns>
    public string GetFullPath(string path)
    {
        var full = Path.GetFullPath(Path.Combine(_root, path));
        return full.StartsWith(Path.GetFullPath(_root) + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            ? full
            : throw new InvalidOperationException("The path is outside the library folder.");
    }

    [GeneratedRegex(@"/Jellyferry/Stream/([A-Za-z0-9_-]+)\?sig=")]
    private static partial Regex RelayUrl();
}
