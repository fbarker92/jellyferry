using System.Collections.Generic;

namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// A file that is streaming.
/// </summary>
/// <param name="Id">The file ID.</param>
/// <param name="Name">The title.</param>
/// <param name="Viewers">Who watches it. Nobody, if Jellyfin reads the file for itself.</param>
/// <param name="Connections">The connections to the debrid service.</param>
/// <param name="Bytes">The bytes sent so far.</param>
/// <param name="Interruptions">How often the connection broke and was continued.</param>
/// <param name="Service">The debrid service that it comes from.</param>
public sealed record StreamInfo(string Id, string Name, IReadOnlyList<ViewerInfo> Viewers, int Connections, long Bytes, int Interruptions, string Service);
