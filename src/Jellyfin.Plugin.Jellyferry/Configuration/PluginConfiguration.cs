using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Jellyferry.Core;
using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.Jellyferry.Configuration;

/// <summary>
/// The plugin settings.
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>
    /// Gets or sets the Real-Debrid API key as versions before 0.11 saved it. <see cref="MoveOldKey"/> empties it.
    /// </summary>
    public string RealDebridApiKey { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the debrid accounts, the preferred one first. There is at most one for each service.
    /// </summary>
    [SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "Jellyfin saves the settings as XML.")]
    public AccountSettings[] Accounts { get; set; } = [];

    /// <summary>
    /// Gets or sets the addresses of the connected release sources. They can hold keys.
    /// </summary>
    [SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "Jellyfin saves the settings as XML.")]
    public string[] ReleaseSources { get; set; } = [];

    /// <summary>
    /// Gets or sets a value indicating whether the library holds only titles that somebody chose, instead of the whole account.
    /// </summary>
    public bool OnlyPicked { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether titles that stream from the debrid service get a cloud on their pictures.
    /// </summary>
    public bool ShowCloud { get; set; } = true;

    /// <summary>
    /// Gets or sets the resolution in lines for everyone without a rule.
    /// </summary>
    public int DefaultResolution { get; set; } = 1080;

    /// <summary>
    /// Gets or sets the two-letter code of the language that releases should have, or nothing for no preference.
    /// </summary>
    public string PreferredLanguage { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the devices and users that prefer another resolution.
    /// </summary>
    [SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "Jellyfin saves the settings as XML.")]
    public ResolutionRule[] ResolutionRules { get; set; } = [];

    /// <summary>
    /// Gets or sets the users who may browse and add titles. Administrators always can.
    /// </summary>
    [SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "Jellyfin saves the settings as XML.")]
    public AccessRule[] AccessRules { get; set; } = [];

    /// <summary>
    /// Gets or sets a value indicating whether Jellyfin's web client gets a "Change source" menu entry.
    /// </summary>
    public bool ShowChangeSource { get; set; } = true;

    /// <summary>
    /// Gets or sets the most connections open to the debrid service at once. Read when Jellyfin starts.
    /// </summary>
    public int MaxConnections { get; set; } = RelayOptions.DefaultMaxConnections;

    /// <summary>
    /// Lists the accounts that can be used.
    /// </summary>
    /// <returns>The services with their keys, the preferred one first.</returns>
    public IReadOnlyList<(DebridService Service, string ApiKey)> ListAccounts()
        => Accounts.Where(a => !string.IsNullOrWhiteSpace(a.ApiKey))
            .Select(a => (Service: DebridService.All.FirstOrDefault(s => s.Key == a.Service), a.ApiKey))
            .Where(a => a.Service is not null)
            .Select(a => (a.Service!, a.ApiKey.Trim()))
            .DistinctBy(a => a.Item1)
            .ToList();

    /// <summary>
    /// Turns the key from an older version into an account.
    /// </summary>
    /// <returns>Whether there was one.</returns>
    public bool MoveOldKey()
    {
        if (string.IsNullOrWhiteSpace(RealDebridApiKey))
        {
            return false;
        }

        var key = DebridService.RealDebrid.Key;
        if (Accounts.FirstOrDefault(a => a.Service == key) is { } account)
        {
            account.ApiKey = RealDebridApiKey;
        }
        else
        {
            Accounts = [new AccountSettings { Service = key, ApiKey = RealDebridApiKey }, .. Accounts];
        }

        RealDebridApiKey = string.Empty;
        return true;
    }
}
