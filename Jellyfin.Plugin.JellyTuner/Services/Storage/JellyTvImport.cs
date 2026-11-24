using System;
using System.IO;
using Jellyfin.Plugin.JellyTuner.Configuration;

namespace Jellyfin.Plugin.JellyTuner.Services.Storage;

/// <summary>
/// Reads everything JellyTV (this plugin's previous name) left on the server: its XML settings plus channels, proxies,
/// EPG sources and accounts from its PostgreSQL schema or its JSON files. Only reads: JellyTV's data stays intact.
/// </summary>
internal static class JellyTvImport
{
    /// <summary>JellyTV plugin identifier (owner of its PostgreSQL schema).</summary>
    internal static readonly Guid LegacyId = new("f8a3c1d7-9b2e-4a5f-8c6d-3e1b7f4a2d9c");

    private const string LegacyPrefix = "jellytv";
    private const string LegacyXml = "Jellyfin.Plugin.JellyTV.xml";
    private const string LegacyFolder = "JellyTV";

    /// <summary>
    /// Builds JellyTV's full configuration as a JellyTuner configuration.
    /// </summary>
    /// <param name="plugin">Active plugin.</param>
    /// <returns>The configuration and where its data came from, or <c>null</c> when JellyTV left nothing.</returns>
    internal static (PluginConfiguration Config, string Source)? Read(Plugin plugin)
    {
        var config = plugin.ReadPluginXml(LegacyXml);
        JellyTunerStoreSnapshot? snapshot = null;
        var source = "XML";

        if (plugin.Storage?.Store is PostgresSchemaStore postgres)
        {
            try
            {
                snapshot = postgres.LoadLegacy(LegacyId, LegacyPrefix);
                source = $"PostgreSQL ({LegacyPrefix}_{LegacyId:N})";
            }
            catch (Exception ex)
            {
                PluginLog.Warn($"[IMPORT] No se pudo leer el esquema de JellyTV: {ex.GetBaseException().Message}");
            }
        }

        if (snapshot is not { HasData: true })
        {
            var configured = config?.JsonDataPath?.Trim();
            var folder = !string.IsNullOrWhiteSpace(configured) && Path.IsPathRooted(configured)
                ? configured
                : Path.Combine(Path.GetDirectoryName(plugin.DataDirectory)!, LegacyFolder);
            if (Directory.Exists(folder))
            {
                snapshot = new JsonFileStore(folder).Load();
                source = $"JSON ({folder})";
            }
        }

        if (snapshot is { HasData: true })
        {
            config ??= new PluginConfiguration();
            config.Channels = snapshot.Channels;
            config.Proxies = snapshot.Proxies;
            config.EpgSources = snapshot.EpgSources;

            // Antes de la 2.0 las cuentas vivían en el XML: se conservan las del XML si el almacén no las tenía.
            if (snapshot.StalkerPortals.Count > 0)
            {
                config.StalkerPortals = snapshot.StalkerPortals;
            }

            if (snapshot.XtreamAccounts.Count > 0)
            {
                config.XtreamAccounts = snapshot.XtreamAccounts;
            }
        }
        else if (config is null)
        {
            return null;
        }
        else
        {
            source = "XML";
        }

        return (config, source);
    }
}
