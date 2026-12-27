using System;
using System.IO;
using System.Security.Cryptography;

namespace Jellyferry.Core;

/// <summary>
/// Keeps the signing key in a file, so existing relay URLs survive a restart.
/// </summary>
public static class SigningKeyFile
{
    private const int KeyLength = 32;

    /// <summary>
    /// Reads the key, creating it on first use.
    /// </summary>
    /// <param name="path">The key file.</param>
    /// <returns>The key.</returns>
    public static byte[] LoadOrCreate(string path)
    {
        if (File.Exists(path))
        {
            var existing = File.ReadAllBytes(path);
            return existing.Length == KeyLength
                ? existing
                : throw new InvalidDataException("The Jellyferry signing key file is damaged. Delete it to create a new key.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var key = RandomNumberGenerator.GetBytes(KeyLength);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using var stream = new FileStream(path, options);
        stream.Write(key);
        return key;
    }
}
