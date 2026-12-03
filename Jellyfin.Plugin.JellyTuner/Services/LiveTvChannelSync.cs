using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.JellyTuner.Models;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.LiveTv;

namespace Jellyfin.Plugin.JellyTuner.Services;

/// <summary>
/// Publica al instante en Live TV los canales que se encienden, apagan o renombran, sin esperar al "Refresh Guide" de Jellyfin
/// (que además vuelve a pedir la guía de todos los canales). Crea, borra o actualiza el ítem del canal en la biblioteca igual que lo
/// hace Jellyfin al refrescar, con el mismo id, así que el siguiente refresco lo reconoce y no lo duplica.
/// </summary>
internal sealed class LiveTvChannelSync
{
    // Nombre del ILiveTvService del plugin y marca que Jellyfin pone a sus canales (ProviderIds["ExternalServiceId"]).
    private const string ServiceName = "JellyTuner";
    private const string ExternalServiceTag = "ExternalServiceId";

    // Sufijo de versión con el que Jellyfin calcula el id interno de un canal (LiveTvDtoService.GetInternalChannelId).
    private const string InternalVersionNumber = "4";

    private readonly ILibraryManager _library;
    private readonly ILiveTvManager _liveTv;

    /// <summary>
    /// Initializes a new instance of the <see cref="LiveTvChannelSync"/> class.
    /// </summary>
    /// <param name="library">Biblioteca de Jellyfin.</param>
    /// <param name="liveTv">Gestor de Live TV de Jellyfin.</param>
    public LiveTvChannelSync(ILibraryManager library, ILiveTvManager liveTv)
    {
        _library = library;
        _liveTv = liveTv;
    }

    /// <summary>Canales que Jellyfin publica: encendidos y con alguna URL (lo mismo que filtra GetChannelsAsync).</summary>
    /// <param name="channels">Canales de la configuración.</param>
    /// <returns>Los canales publicables, por id.</returns>
    public static Dictionary<string, ChannelEntry> Published(IEnumerable<ChannelEntry> channels)
        => channels
            .Where(static c => c.IsEnabled && c.Sources.Any(static s => !string.IsNullOrWhiteSpace(s.Url)))
            .GroupBy(static c => c.Id, StringComparer.Ordinal)
            .ToDictionary(static g => g.Key, static g => g.First(), StringComparer.Ordinal);

    /// <summary>Lleva Live TV del estado anterior al nuevo: borra los que dejaron de publicarse, crea los nuevos y renombra.</summary>
    /// <param name="before">Canales publicados antes del cambio.</param>
    /// <param name="after">Canales publicados después del cambio.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Cuántos se crearon, borraron y actualizaron.</returns>
    public async Task<(int Added, int Removed, int Updated)> ApplyAsync(
        IReadOnlyDictionary<string, ChannelEntry> before,
        IReadOnlyDictionary<string, ChannelEntry> after,
        CancellationToken cancellationToken)
    {
        int added = 0, removed = 0, updated = 0;
        foreach (var id in before.Keys.Where(id => !after.ContainsKey(id)))
        {
            if (_library.GetItemById(InternalId(id)) is LiveTvChannel item)
            {
                _library.DeleteItem(item, new DeleteOptions { DeleteFileLocation = false });
                removed++;
            }
        }

        var toCreateOrUpdate = after.Values
            .Where(c => !before.TryGetValue(c.Id, out var old)
                || !string.Equals(old.Name, c.Name, StringComparison.Ordinal)
                || !string.Equals(old.LogoUrl, c.LogoUrl, StringComparison.Ordinal))
            .ToList();
        if (toCreateOrUpdate.Count == 0)
        {
            return (added, removed, updated);
        }

        var folder = _liveTv.GetInternalLiveTvFolder(cancellationToken);
        foreach (var channel in toCreateOrUpdate)
        {
            // Solo se actualiza un canal que ya estaba publicado (renombre o logo). Uno que pasa a publicarse se crea siempre: la
            // caché de Jellyfin puede devolver el ítem de un canal ya borrado, y actualizar ese fantasma no lo vuelve a la base.
            if (before.ContainsKey(channel.Id) && _library.GetItemById(InternalId(channel.Id)) is LiveTvChannel existing)
            {
                existing.Name = channel.Name;
                SetLogo(existing, channel.LogoUrl);
                await _library.UpdateItemAsync(existing, folder, ItemUpdateType.MetadataEdit, cancellationToken).ConfigureAwait(false);
                updated++;
                continue;
            }

            var item = new LiveTvChannel
            {
                Id = InternalId(channel.Id),
                Name = channel.Name,
                DateCreated = DateTime.UtcNow,
                ParentId = folder.Id,
                ChannelType = ChannelType.TV,
                ServiceName = ServiceName,
                ExternalId = channel.Id,
                Number = string.Empty
            };
            item.SetProviderId(ExternalServiceTag, ServiceName);
            SetLogo(item, channel.LogoUrl);
            _library.CreateItem(item, folder);
            added++;
        }

        return (added, removed, updated);
    }

    // Mismo id que Jellyfin: GetNewItemId(("JellyTuner" + idExterno + "4").ToLowerInvariant(), typeof(LiveTvChannel)).
    private Guid InternalId(string channelId)
        => _library.GetNewItemId((ServiceName + channelId + InternalVersionNumber).ToLowerInvariant(), typeof(LiveTvChannel));

    private static void SetLogo(LiveTvChannel item, string? logoUrl)
    {
        if (!string.IsNullOrWhiteSpace(logoUrl))
        {
            item.SetImagePath(ImageType.Primary, logoUrl);
        }
    }
}
