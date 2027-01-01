using System.Collections.Generic;

namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// The state of the plugin.
/// </summary>
/// <param name="Version">The plugin's version.</param>
/// <param name="ServerVersion">Jellyfin's version.</param>
/// <param name="Accounts">The services that have an API key, the preferred one first.</param>
/// <param name="Services">All services that can be set up.</param>
/// <param name="Sources">The number of release sources.</param>
/// <param name="Folders">The library folders.</param>
/// <param name="Sync">How the sync is doing.</param>
/// <param name="Streams">What is streaming.</param>
/// <param name="Connections">The open connections to the debrid service.</param>
/// <param name="MaxConnections">The most that can be open.</param>
public sealed record StatusInfo(
    string Version,
    string ServerVersion,
    IReadOnlyList<string> Accounts,
    IReadOnlyList<ServiceInfo> Services,
    int Sources,
    IReadOnlyList<LibraryFolderInfo> Folders,
    SyncInfo Sync,
    IReadOnlyList<StreamInfo> Streams,
    int Connections,
    int MaxConnections);
