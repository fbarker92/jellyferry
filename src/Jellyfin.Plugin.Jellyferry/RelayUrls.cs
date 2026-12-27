using System.Net;
using Jellyferry.Core;
using MediaBrowser.Controller;

namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// Builds the signed relay URLs that go into .strm files.
/// </summary>
public class RelayUrls
{
    private readonly UrlSigner _signer;
    private readonly IServerApplicationHost _applicationHost;

    /// <summary>
    /// Initializes a new instance of the <see cref="RelayUrls"/> class.
    /// </summary>
    /// <param name="signer">The URL signer.</param>
    /// <param name="applicationHost">The Jellyfin server.</param>
    public RelayUrls(UrlSigner signer, IServerApplicationHost applicationHost)
    {
        _signer = signer;
        _applicationHost = applicationHost;
    }

    /// <summary>
    /// Builds the URL for a file. It uses the server's own address, so ports and base URLs are right.
    /// </summary>
    /// <param name="fileId">The file ID.</param>
    /// <returns>The signed URL.</returns>
    public string Create(string fileId)
        => _applicationHost.GetApiUrlForLocalAccess(IPAddress.Loopback, false) + RelayController.StreamPath + fileId + "?sig=" + _signer.Sign(fileId);
}
