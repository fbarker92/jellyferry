using System.Collections.Generic;

namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// The state of the plugin.
/// </summary>
/// <param name="Version">The plugin's version.</param>
/// <param name="ServerVersion">Jellyfin's version.</param>
/// <param name="HasKey">Whether an API key is set.</param>
/// <param name="Sources">The number of release sources.</param>
/// <param name="Folders">The library folders.</param>
/// <param name="Sync">How the sync is doing.</param>
/// <param name="Streams">What is streaming.</param>
/// <param name="Connections">The open connections to the debrid service.</param>
/// <param name="MaxConnections">The most that can be open.</param>
public sealed record StatusInfo(
    string Version,
    string ServerVersion,
    bool HasKey,
    int Sources,
    IReadOnlyList<LibraryFolderInfo> Folders,
    SyncInfo Sync,
    IReadOnlyList<StreamInfo> Streams,
    int Connections,
    int MaxConnections);
