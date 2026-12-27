using System;
using System.Security.Cryptography;
using System.Text;

namespace Jellyferry.Core;

/// <summary>
/// Signs file IDs so that only URLs made by this server are accepted.
/// </summary>
public sealed class UrlSigner
{
    private readonly byte[] _key;

    /// <summary>
    /// Initializes a new instance of the <see cref="UrlSigner"/> class.
    /// </summary>
    /// <param name="key">The secret key, at least 32 bytes.</param>
    public UrlSigner(byte[] key)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentOutOfRangeException.ThrowIfLessThan(key.Length, 32, nameof(key));
        _key = key;
    }

    /// <summary>
    /// Signs a file ID.
    /// </summary>
    /// <param name="fileId">The file ID.</param>
    /// <returns>The signature as lower-case hex.</returns>
    public string Sign(string fileId) => Convert.ToHexStringLower(Compute(fileId));

    /// <summary>
    /// Checks a signature in constant time.
    /// </summary>
    /// <param name="fileId">The file ID.</param>
    /// <param name="signature">The signature from the URL.</param>
    /// <returns>Whether the signature matches.</returns>
    public bool Verify(string fileId, string? signature)
        => signature is not null
            && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(Sign(fileId)), Encoding.UTF8.GetBytes(signature));

    private byte[] Compute(string fileId) => HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes("stream:" + fileId));
}
