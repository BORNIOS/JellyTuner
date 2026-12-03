using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.JellyTuner.Configuration;
using Jellyfin.Plugin.JellyTuner.Models;

namespace Jellyfin.Plugin.JellyTuner.Services.Providers;

/// <summary>
/// Catálogo de proveedores FAST: lista sus canales, los importa al plugin, traduce a la dirección de reproducción de hoy
/// las direcciones internas que guardan los canales importados, y produce la guía de esos canales.
/// </summary>
internal sealed class ProviderCatalogService
{
    // Horas de guía hacia adelante que se descargan de cada proveedor.
    private const int GuideHours = 48;

    private static readonly TimeSpan ListCacheLifetime = TimeSpan.FromMinutes(15);

    private readonly UpstreamClientService _upstream;
    private readonly IReadOnlyList<IChannelProvider> _providers;
    private readonly ConcurrentDictionary<string, (DateTimeOffset At, IReadOnlyList<ProviderChannel> Channels)> _lists = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (DateTimeOffset At, IReadOnlyList<ProviderCategory> Categories)> _categories = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, StalkerProvider> _portals = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, XtreamProvider> _xtream = new(StringComparer.Ordinal);

    /// <summary>
    /// Initializes a new instance of the <see cref="ProviderCatalogService"/> class.
    /// </summary>
    /// <param name="upstream">Da el cliente HTTP directo o con salida por país.</param>
    public ProviderCatalogService(UpstreamClientService upstream)
        : this(upstream, [new PlutoProvider(), new PlexProvider(), new TubiProvider(), new RuntimeProvider(), new CanelaProvider(), new RokuProvider()])
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ProviderCatalogService"/> class with the given providers.
    /// </summary>
    /// <param name="upstream">Da el cliente HTTP directo o con salida por país.</param>
    /// <param name="providers">Proveedores disponibles.</param>
    internal ProviderCatalogService(UpstreamClientService upstream, IReadOnlyList<IChannelProvider> providers)
    {
        _upstream = upstream;
        _providers = providers;
    }

    /// <summary>Gets los proveedores disponibles: los fijos y una entrada por cada cuenta de portal MAC o Xtream configurada.</summary>
    internal IReadOnlyList<IChannelProvider> All => [.. _providers, .. Portals(), .. XtreamAccounts()];

    /// <summary>Busca un proveedor por su id.</summary>
    /// <param name="id">Id del proveedor.</param>
    /// <returns>El proveedor, o <c>null</c> si no existe.</returns>
    internal IChannelProvider? Get(string id)
        => All.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>El proveedor de TS continuo (portal MAC o Xtream) al que pertenece la dirección interna de un canal.</summary>
    /// <param name="url">Dirección interna (<c>jtv-provider://stb-…</c> o <c>…/xc-…/channel/…</c>).</param>
    /// <param name="provider">El proveedor.</param>
    /// <returns><c>true</c> si la dirección es de un portal o cuenta Xtream configurados.</returns>
    internal bool TryGetContinuousTs(string? url, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IContinuousTsProvider? provider)
    {
        provider = ProviderUrl.TryParseChannel(url, out var providerId, out _) ? Get(providerId) as IContinuousTsProvider : null;
        return provider is not null;
    }

    /// <summary>Olvida la sesión y el catálogo recordado de una cuenta de portal MAC (al borrarla o editarla).</summary>
    /// <param name="portalId">Id de la cuenta.</param>
    internal void ForgetPortal(string portalId) => Forget(_portals, portalId, StalkerProvider.ProviderId(portalId), static p => p.Dispose());

    /// <summary>Olvida el catálogo recordado de una cuenta Xtream (al borrarla o editarla).</summary>
    /// <param name="xtreamId">Id corto de la cuenta (no es una credencial).</param>
    internal void ForgetXtream(string xtreamId) => Forget(_xtream, xtreamId, XtreamProvider.ProviderId(xtreamId), static _ => { });

    private void Forget<T>(ConcurrentDictionary<string, T> instances, string instanceKey, string providerId, Action<T> dispose)
    {
        if (instances.TryRemove(instanceKey, out var old))
        {
            dispose(old);
        }

        foreach (var key in _lists.Keys.Where(k => k.StartsWith(providerId + "|", StringComparison.Ordinal)).Concat(_categories.Keys.Where(k => k.StartsWith(providerId + "|", StringComparison.Ordinal))).ToList())
        {
            _lists.TryRemove(key, out _);
            _categories.TryRemove(key, out _);
        }
    }

    /// <summary>Lista las categorías de un proveedor por categorías (se recuerdan 15 minutos).</summary>
    /// <param name="provider">Proveedor.</param>
    /// <param name="refresh">Ignora lo recordado.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Las categorías.</returns>
    internal async Task<IReadOnlyList<ProviderCategory>> ListCategoriesAsync(ICategorizedProvider provider, bool refresh, CancellationToken cancellationToken)
    {
        var key = provider.Id + "|categories";
        if (!refresh && _categories.TryGetValue(key, out var cached) && DateTimeOffset.UtcNow - cached.At < ListCacheLifetime)
        {
            return cached.Categories;
        }

        using var lease = Lease(null, "provider:" + provider.Id);
        var categories = await provider.ListCategoriesAsync(lease.Client, cancellationToken).ConfigureAwait(false);
        _categories[key] = (DateTimeOffset.UtcNow, categories);
        PluginLog.Info($"[PROVIDER] {provider.Name}: {categories.Count} categorías.");
        return categories;
    }

    /// <summary>Lista los canales de una categoría (se recuerdan 15 minutos por categoría).</summary>
    /// <param name="provider">Proveedor.</param>
    /// <param name="categoryId">Id de la categoría.</param>
    /// <param name="refresh">Ignora lo recordado.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Los canales de la categoría.</returns>
    internal async Task<IReadOnlyList<ProviderChannel>> ListCategoryAsync(ICategorizedProvider provider, string categoryId, bool refresh, CancellationToken cancellationToken)
    {
        var key = provider.Id + "|cat:" + categoryId;
        if (!refresh && _lists.TryGetValue(key, out var cached) && DateTimeOffset.UtcNow - cached.At < ListCacheLifetime)
        {
            return cached.Channels;
        }

        // Los nombres de las categorías acompañan a cada canal (de ahí sale su categoría en el plugin).
        await ListCategoriesAsync(provider, refresh: false, cancellationToken).ConfigureAwait(false);
        using var lease = Lease(null, "provider:" + provider.Id);
        var channels = await provider.ListCategoryAsync(categoryId, lease.Client, cancellationToken).ConfigureAwait(false);
        _lists[key] = (DateTimeOffset.UtcNow, channels);
        PluginLog.Info($"[PROVIDER] {provider.Name}: {channels.Count} canales en la categoría {categoryId}.");
        return channels;
    }

    // Una instancia por cuenta (guarda la sesión del portal); se rehace si cambian su dirección o su MAC.
    private IEnumerable<StalkerProvider> Portals()
    {
        foreach (var portal in Plugin.Instance?.Configuration.StalkerPortals ?? [])
        {
            if (string.IsNullOrWhiteSpace(portal.Id) || string.IsNullOrWhiteSpace(portal.Url) || string.IsNullOrWhiteSpace(portal.Mac))
            {
                continue;
            }

            var current = _portals.GetOrAdd(portal.Id, _ => new StalkerProvider(portal));
            if (!ReferenceEquals(current.Portal, portal)
                && (current.Portal.Url != portal.Url || current.Portal.Mac != portal.Mac || current.Portal.Name != portal.Name))
            {
                ForgetPortal(portal.Id);
                current = _portals.GetOrAdd(portal.Id, _ => new StalkerProvider(portal));
            }

            yield return current;
        }
    }

    // Una instancia por cuenta Xtream; se rehace si cambian su servidor, usuario, contraseña o nombre.
    private IEnumerable<XtreamProvider> XtreamAccounts()
    {
        foreach (var account in Plugin.Instance?.Configuration.XtreamAccounts ?? [])
        {
            if (string.IsNullOrWhiteSpace(account.Id) || string.IsNullOrWhiteSpace(account.Url) || string.IsNullOrWhiteSpace(account.Username))
            {
                continue;
            }

            var current = _xtream.GetOrAdd(account.Id, _ => new XtreamProvider(account));
            if (!ReferenceEquals(current.Account, account)
                && (current.Account.Url != account.Url || current.Account.Username != account.Username || current.Account.Password != account.Password || current.Account.Name != account.Name))
            {
                ForgetXtream(account.Id);
                current = _xtream.GetOrAdd(account.Id, _ => new XtreamProvider(account));
            }

            yield return current;
        }
    }

    /// <summary>Lista el catálogo de un proveedor (se recuerda 15 minutos por proveedor y país de salida).</summary>
    /// <param name="provider">Proveedor.</param>
    /// <param name="exitCountry">País por el que se consulta, o <c>null</c> para la IP del servidor.</param>
    /// <param name="refresh">Ignora lo recordado.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Los canales del catálogo.</returns>
    internal async Task<IReadOnlyList<ProviderChannel>> ListAsync(IChannelProvider provider, string? exitCountry, bool refresh, CancellationToken cancellationToken)
    {
        var key = provider.Id + "|" + ProxyPoolService.NormalizeCountry(exitCountry);
        if (!refresh && _lists.TryGetValue(key, out var cached) && DateTimeOffset.UtcNow - cached.At < ListCacheLifetime)
        {
            return cached.Channels;
        }

        using var lease = Lease(exitCountry, "provider:" + provider.Id);
        var channels = await provider.ListChannelsAsync(lease.Client, cancellationToken).ConfigureAwait(false);
        _lists[key] = (DateTimeOffset.UtcNow, channels);
        PluginLog.Info($"[PROVIDER] {provider.Name}: {channels.Count} canales en el catálogo{(UpstreamClientService.RequiresExit(exitCountry) ? $" (salida {exitCountry})" : string.Empty)}.");
        return channels;
    }

    /// <summary>Cuántos canales de un proveedor hay ya importados.</summary>
    /// <param name="config">Configuración del plugin.</param>
    /// <param name="providerId">Id del proveedor.</param>
    /// <returns>El número de canales.</returns>
    internal static int CountImported(PluginConfiguration config, string providerId)
        => config.Channels.Count(c => c.Sources.Any(s => IsChannelOf(s.Url, providerId)));

    /// <summary>
    /// Importa canales del catálogo: crea cada canal con su dirección interna, su logo y su id de guía, y da de alta la guía del
    /// proveedor si aún no estaba. Lo que ya está importado no se toca.
    /// </summary>
    /// <param name="config">Configuración del plugin.</param>
    /// <param name="provider">Proveedor.</param>
    /// <param name="catalog">Catálogo del que se importa.</param>
    /// <param name="channelIds">Ids de los canales elegidos.</param>
    /// <param name="exitCountry">País de salida de las fuentes nuevas, o <c>null</c>.</param>
    /// <param name="backupOf">Por id de canal del proveedor, el id de un canal que ya existe al que se añade como fuente de respaldo (en vez de crear otro canal).</param>
    /// <returns>Cuántos se importaron, cuántos ya estaban, cuántos se añadieron como respaldo y si se añadió la guía.</returns>
    internal static (int Imported, int Existing, int BackedUp, bool GuideAdded) Import(
        PluginConfiguration config,
        IChannelProvider provider,
        IReadOnlyList<ProviderChannel> catalog,
        IReadOnlyCollection<string> channelIds,
        string? exitCountry,
        IReadOnlyDictionary<string, string>? backupOf = null)
    {
        // STBEmu y Xtream atan su enlace/token a la IP que lo pidió (su cliente no pasa por proxy); por eso ignoran el país de salida:
        // reproducir por otra IP daría 403 o un falso "vivo". Los FAST públicos sí admiten salida por país.
        var exit = provider is IContinuousTsProvider or XtreamProvider ? string.Empty : ProxyPoolService.NormalizeCountry(exitCountry);

        // Cada canal guarda el tipo de lo que ES: Xtream como Xtream, STBEmu como STBEmu, los FAST públicos como FAST.
        var importType = provider is XtreamProvider ? ChannelEntry.XtreamType
            : provider is StalkerProvider ? ChannelEntry.StbEmuType
            : ChannelEntry.FastType;
        var wanted = new HashSet<string>(channelIds, StringComparer.Ordinal);
        var known = config.Channels.SelectMany(static c => c.Sources).Select(static s => s.Url).ToHashSet(StringComparer.Ordinal);
        int imported = 0, existing = 0, backedUp = 0;
        foreach (var channel in catalog.Where(c => wanted.Contains(c.Id)))
        {
            var url = ProviderUrl.Channel(provider.Id, channel.Id);
            if (known.Contains(url))
            {
                existing++;
                continue;
            }

            var source = new ChannelSource { Label = provider.Name, Url = url, Type = importType, ExitCountry = exit.Length > 0 ? exit : null };

            // El administrador pidió que sea respaldo de un canal que ya tiene: se añade como última fuente y no se crea otro canal.
            string? targetId = null;
            var target = backupOf is not null && backupOf.TryGetValue(channel.Id, out targetId)
                ? config.Channels.FirstOrDefault(c => string.Equals(c.Id, targetId, StringComparison.Ordinal))
                : null;
            if (target is not null)
            {
                target.EnsureMigratedSources();
                target.Sources.Add(source);
                known.Add(url);
                backedUp++;
                continue;
            }

            known.Add(url);
            config.Channels.Add(new ChannelEntry
            {
                Name = channel.Name,
                Type = importType,
                Url = url,
                Sources = [source],
                LogoUrl = channel.Logo,
                TvgId = channel.Id,
                Category = ProviderCategories.Map(channel.Group, channel.Name),
                Country = channel.Country,
                IsEnabled = true
            });
            imported++;
        }

        // Importado o añadido como respaldo, el canal ya trae la identidad del proveedor (nombre y país).
        foreach (var ch in config.Channels)
        {
            Identity.ChannelIdentityService.EnsureProviderIdentity(ch);
        }

        var guideUrl = ProviderUrl.Guide(provider.Id);
        var guideAdded = imported + backedUp > 0 && !config.EpgSources.Any(s => string.Equals(s.Url, guideUrl, StringComparison.Ordinal));
        if (guideAdded)
        {
            config.EpgSources.Add(new EpgSource { Name = provider.Name + " (JellyTuner)", Url = guideUrl, IsEnabled = true });
        }

        return (imported, existing, backedUp, guideAdded);
    }

    /// <summary>
    /// Traduce la dirección interna de un canal a la dirección con la que se reproduce hoy (con su token vigente).
    /// </summary>
    /// <param name="url">Dirección interna (<c>jtv-provider://…/channel/…</c>).</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>El resultado de la resolución, listo para abrir una sesión del relay.</returns>
    internal async Task<ResolvedStream> ResolveAsync(string url, CancellationToken cancellationToken)
    {
        if (!ProviderUrl.TryParseChannel(url, out var providerId, out var channelId))
        {
            throw new InvalidOperationException("Dirección de proveedor no válida: " + url);
        }

        var provider = Get(providerId) ?? throw new InvalidOperationException("Proveedor desconocido: " + providerId);
        using var lease = Lease(ExitCountryOf(url), url);
        var stream = await provider.ResolveStreamAsync(channelId, lease.Client, cancellationToken).ConfigureAwait(false);
        PluginLog.Info($"[PROVIDER] {provider.Name}: canal {channelId} resuelto.");
        // STBEmu entrega MPEG-TS continuo (…/live.php?…&extension=ts), no una lista HLS. Xtream es HLS (…/live/u/p/id.m3u8).
        var isHls = provider is not IContinuousTsProvider;
        return new ResolvedStream
        {
            OriginalUrl = url,
            FinalUrl = stream.Url,
            BaseUrl = BaseOf(stream.Url),
            ContentType = isHls ? "application/vnd.apple.mpegurl" : "video/mp2t",
            ResolvedAt = DateTimeOffset.UtcNow,
            TokenExpiry = stream.Expiry,
            IsHls = isHls,
            TokenValue = stream.Token,
            RedirectChain = [url, stream.Url],
            PlaylistPollUrl = stream.Url
        };
    }

    /// <summary>
    /// Escribe en XMLTV la guía de los canales importados de un proveedor (la sincronización de la guía la lee como cualquier
    /// otra fuente).
    /// </summary>
    /// <param name="config">Configuración del plugin.</param>
    /// <param name="providerId">Id del proveedor.</param>
    /// <param name="path">Archivo de destino.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Una tarea que termina cuando el archivo está escrito.</returns>
    internal async Task WriteGuideAsync(PluginConfiguration config, string providerId, string path, CancellationToken cancellationToken)
    {
        var provider = Get(providerId) ?? throw new InvalidOperationException("Proveedor desconocido: " + providerId);
        var nameById = new Dictionary<string, string>(StringComparer.Ordinal);
        var exitById = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var channel in config.Channels)
        {
            foreach (var source in channel.Sources.Where(s => IsChannelOf(s.Url, providerId)))
            {
                if (ProviderUrl.TryParseChannel(source.Url, out _, out var id) && id.Length > 0 && nameById.TryAdd(id, channel.Name))
                {
                    exitById[id] = UpstreamClientService.RequiresExit(source.ExitCountry) ? source.ExitCountry!.Trim().ToUpperInvariant() : string.Empty;
                }
            }
        }

        // Canales sin fuente de este proveedor pero que la identidad (iptv-org) enlaza con su guía: id de la guía → tvg-id del canal.
        var linked = providerId == "plex" ? await LinkedPlexChannelsAsync(config, nameById.Keys, cancellationToken).ConfigureAwait(false) : [];
        if (nameById.Count == 0 && linked.Count == 0)
        {
            ProviderGuideWriter.Write(path, [], []);
            return;
        }

        // Cada canal se pide por el país de salida de su fuente: el catálogo y la guía de Pluto o Plex dependen del país, y un canal
        // de México pedido por la salida de EE. UU. vuelve vacío. Los enlazados por identidad van con los que no usan salida.
        var channels = new List<ProviderChannel>();
        var programmes = new List<ProviderProgramme>();
        var groups = nameById.Keys.GroupBy(id => exitById[id]).ToDictionary(static g => g.Key, static g => g.ToList(), StringComparer.Ordinal);
        if (linked.Count > 0)
        {
            groups.TryAdd(string.Empty, []);
        }

        foreach (var (exitKey, ids) in groups)
        {
            var exit = exitKey.Length == 0 ? null : exitKey;
            // Un catálogo por categorías (miles de canales) no se baja entero para la guía: basta con los ids importados.
            var catalog = ids.Count == 0 || provider is ICategorizedProvider ? [] : await ListAsync(provider, exit, refresh: false, cancellationToken).ConfigureAwait(false);
            var group = catalog.Where(c => ids.Contains(c.Id)).ToList();

            // Un canal que no está en el catálogo que ve este servidor (Plex enseña el de su país) sigue teniendo guía: se pide igual.
            group.AddRange(ids.Where(id => !group.Exists(c => c.Id == id)).Select(id => new ProviderChannel(id, nameById[id], null, null, null, null, null)));
            if (exit is null)
            {
                group.AddRange(linked.Select(static l => new ProviderChannel(l.GuideId, l.Name, null, null, null, null, null)));
            }

            using var lease = Lease(exit, "provider:" + provider.Id);
            programmes.AddRange(await provider.GetProgrammesAsync(lease.Client, group, GuideHours, cancellationToken).ConfigureAwait(false));
            channels.AddRange(group);
            PluginLog.Info($"[PROVIDER] {provider.Name}: salida {exit ?? "local"} → {group.Count} canal(es), {catalog.Count} en su catálogo.");
        }

        // Los enlazados se publican con el tvg-id del canal, así la guía le llega por id.
        var tvgByGuide = linked.ToDictionary(static l => l.GuideId, static l => l.TvgId, StringComparer.Ordinal);
        channels = channels.ConvertAll(c => tvgByGuide.TryGetValue(c.Id, out var tvg) ? c with { Id = tvg } : c);
        programmes = programmes.Select(p => tvgByGuide.TryGetValue(p.ChannelId, out var tvg) ? p with { ChannelId = tvg } : p).ToList();

        PluginLog.Info($"[PROVIDER] {provider.Name}: guía de {channels.Count} canal(es) ({linked.Count} por identidad), {programmes.Count} programa(s).");
        ProviderGuideWriter.Write(path, channels, programmes);
    }

    // Canales habilitados con tvg-id, sin fuente de Plex, cuyo canal de iptv-org tiene guía en Plex.
    private static async Task<List<(string GuideId, string TvgId, string Name)>> LinkedPlexChannelsAsync(PluginConfiguration config, IEnumerable<string> importedIds, CancellationToken cancellationToken)
    {
        var result = new List<(string GuideId, string TvgId, string Name)>();
        var identity = Plugin.Instance?.ChannelIdentity;
        if (identity is null)
        {
            return result;
        }

        var imported = importedIds.Select(static id => id[(id.LastIndexOf('-') + 1)..]).ToHashSet(StringComparer.Ordinal);
        foreach (var channel in config.Channels.Where(static c => c.IsEnabled && !string.IsNullOrWhiteSpace(c.TvgId) && !c.Sources.Exists(static s => IsChannelOf(s.Url, "plex"))))
        {
            var tvgId = channel.TvgId!.Trim();
            var found = (channel.Identity?.IptvOrgId is { Length: > 0 } iptvOrgId ? await identity.GetByIdAsync(iptvOrgId, cancellationToken).ConfigureAwait(false) : null)
                ?? await identity.GetByIdAsync(tvgId, cancellationToken).ConfigureAwait(false);
            if (found?.Plex is { Length: > 0 } key && !imported.Contains(key) && !result.Exists(r => r.GuideId == key))
            {
                result.Add((key, tvgId, channel.Name));
            }
        }

        return result;
    }

    // El cliente sin país de salida es el compartido del plugin: liberarlo rompería todas las descargas. Solo se libera el que lleva proxy.
    private ClientLease Lease(string? exitCountry, string stickyKey)
        => new(_upstream.For(exitCountry, stickyKey), UpstreamClientService.RequiresExit(exitCountry));

    private static bool IsChannelOf(string? url, string providerId)
        => ProviderUrl.TryParseChannel(url, out var provider, out _) && string.Equals(provider, providerId, StringComparison.OrdinalIgnoreCase);

    // El país de salida que el administrador eligió para la fuente con esta dirección.
    private static string? ExitCountryOf(string url)
        => Plugin.Instance?.Configuration.Channels
            .SelectMany(static c => c.Sources)
            .FirstOrDefault(s => string.Equals(s.Url, url, StringComparison.Ordinal))?.ExitCountry;

    private static string BaseOf(string url)
    {
        var withoutQuery = url.Split('?')[0];
        return withoutQuery[..(withoutQuery.LastIndexOf('/') + 1)];
    }

    private sealed class ClientLease(HttpClient client, bool owned) : IDisposable
    {
        public HttpClient Client => client;

        public void Dispose()
        {
            if (owned)
            {
                client.Dispose();
            }
        }
    }
}
