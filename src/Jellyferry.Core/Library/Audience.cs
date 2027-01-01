using System;
using System.Collections.Generic;
using System.Linq;

namespace Jellyferry.Core.Library;

/// <summary>
/// Knows whose libraries each file belongs to. Copies of a file count as one, whichever torrent or account they are in.
/// </summary>
internal sealed class Audience
{
    private readonly Dictionary<LibraryOwner, HashSet<string>> _own = [];
    private readonly HashSet<string> _forAll = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _pickedForAll = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Initializes a new instance of the <see cref="Audience"/> class.
    /// </summary>
    /// <param name="files">All files in the accounts.</param>
    /// <param name="libraries">Whose libraries the torrents were added for, by torrent ID.</param>
    /// <param name="picks">What was added in the browser, by torrent ID.</param>
    /// <param name="owners">The users who have libraries of their own.</param>
    public Audience(
        IEnumerable<ArrangedFile> files,
        IReadOnlyDictionary<string, TorrentLibraries> libraries,
        IReadOnlyDictionary<string, PickedTitle> picks,
        IReadOnlyList<LibraryOwner> owners)
    {
        foreach (var file in files)
        {
            var key = file.File.GetCopyKey();
            var torrentId = FileId.TryParse(file.File.Id, out var id, out _) ? id : string.Empty;
            var added = libraries.GetValueOrDefault(torrentId);
            var own = owners.Where(o => added?.Users.Contains(o.UserId) == true).ToList();
            foreach (var owner in own)
            {
                if (!_own.TryGetValue(owner, out var keys))
                {
                    _own[owner] = keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                }

                keys.Add(key);
            }

            // Also for users who no longer have libraries of their own.
            var isPicked = added is null ? picks.ContainsKey(torrentId) : added.Users.Any(u => !own.Exists(o => o.UserId == u));
            if (isPicked)
            {
                _pickedForAll.Add(key);
            }

            // What was in the account before does not leave the others when somebody adds it.
            if (isPicked || added is null or { WasThere: true })
            {
                _forAll.Add(key);
            }
        }
    }

    /// <summary>
    /// Tells whether a file goes to the libraries that are not anybody's own.
    /// </summary>
    /// <param name="file">The file.</param>
    /// <returns>Whether it does.</returns>
    public bool IsForAll(DebridFile file) => _forAll.Contains(file.GetCopyKey());

    /// <summary>
    /// Tells whether a file that somebody added was added for everyone.
    /// </summary>
    /// <param name="file">The file.</param>
    /// <returns>Whether it was.</returns>
    public bool IsPickedForAll(DebridFile file) => _pickedForAll.Contains(file.GetCopyKey());

    /// <summary>
    /// Tells whether a file goes to a user's own library.
    /// </summary>
    /// <param name="owner">The user.</param>
    /// <param name="file">The file.</param>
    /// <returns>Whether it does.</returns>
    public bool IsFor(LibraryOwner owner, DebridFile file) => _own.TryGetValue(owner, out var keys) && keys.Contains(file.GetCopyKey());
}
