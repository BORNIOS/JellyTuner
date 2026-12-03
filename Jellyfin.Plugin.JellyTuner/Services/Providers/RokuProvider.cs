using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.JellyTuner.Services.Providers;

/// <summary>
/// Canales en vivo de The Roku Channel (app.roku.com), sin cuenta. El catálogo y la guía son públicos; la reproducción la pide una
/// sesión anónima de la web (cookies y token CSRF de la página <c>/watch</c>). Roku cifra con DRM (Widevine/FairPlay) parte de sus
/// canales y eso solo se sabe al pedir la reproducción: esos no pueden pasar por el relay, así que se comprueban una vez al día y no
/// se ofrecen. Los demás son HLS normal, a veces con AES-128 de llave pública, que el relay y Jellyfin reproducen.
/// </summary>
internal sealed class RokuProvider : IChannelProvider
{
    private const string Site = "https://app.roku.com";
    private const int ProbeParallelism = 6;
    private const int GuideParallelism = 6;

    // El token de la lista maestra (jwt) vale 6 h: se renueva antes.
    private static readonly TimeSpan StreamLifetime = TimeSpan.FromHours(5.5);

    // Un canal puede pasar a DRM o dejar de tenerlo: se vuelve a comprobar a diario.
    private static readonly TimeSpan DrmCheckLifetime = TimeSpan.FromHours(24);

    // Categorías de Roku que no dicen de qué es el canal.
    private static readonly HashSet<string> GenericCategories = new(StringComparer.OrdinalIgnoreCase) { "Canales mexicanos", "Agregados recientemente", "Entretenimiento", "Recently added", "Entertainment" };

    private static readonly Regex Csrf = new("csrf:\\s*\"([^\"]+)\"", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex StationId = new("[?&]tpl_stationId=([0-9a-fA-F]+)", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    // Canales que no se pueden ver por el relay: con DRM, o que Roku no tiene como contenido (accesos a otras apps como «HBO Max»
    // o «Apple TV», números 3000+ de su guía, que responden 404). Se ocultan del catálogo y se vuelven a comprobar a diario.
    private readonly ConcurrentDictionary<string, (bool Hidden, DateTimeOffset At)> _hidden = new(StringComparer.Ordinal);

    /// <inheritdoc/>
    public string Id => "roku";

    /// <inheritdoc/>
    public string Name => "The Roku Channel";

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ProviderChannel>> ListChannelsAsync(HttpClient client, CancellationToken cancellationToken)
    {
        var json = await ProviderHttp.GetAsync(client, Site + "/api/v4/epg", null, cancellationToken).ConfigureAwait(false);
        var channels = ParseChannels(json);
        var pending = channels.Where(c => !_hidden.TryGetValue(c.Id, out var known) || DateTimeOffset.UtcNow - known.At > DrmCheckLifetime).ToList();
        if (pending.Count > 0)
        {
            var session = await SessionAsync(client, pending[0].Id, cancellationToken).ConfigureAwait(false);
            using var gate = new SemaphoreSlim(ProbeParallelism);
            await Task.WhenAll(pending.Select(async channel =>
            {
                await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    await PlaybackAsync(client, session, channel.Id, cancellationToken).ConfigureAwait(false);
                }
                catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
                {
                    _hidden[channel.Id] = (true, DateTimeOffset.UtcNow);
                }
                catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or JsonException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
                {
                    // Sin respuesta no se sabe si tiene DRM: se ofrece y, si lo tiene, lo dirá al reproducirse.
                }
                finally
                {
                    gate.Release();
                }
            })).ConfigureAwait(false);
        }

        return channels.Where(c => !(_hidden.TryGetValue(c.Id, out var known) && known.Hidden)).ToList();
    }

    /// <inheritdoc/>
    public async Task<ProviderStream> ResolveStreamAsync(string channelId, HttpClient client, CancellationToken cancellationToken)
    {
        var session = await SessionAsync(client, channelId, cancellationToken).ConfigureAwait(false);
        string? url;
        try
        {
            url = await PlaybackAsync(client, session, channelId, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            _hidden[channelId] = (true, DateTimeOffset.UtcNow);
            throw new InvalidOperationException($"Roku no tiene {channelId} como canal en vivo: es un acceso a otra app o suscripción.", ex);
        }

        if (url is null)
        {
            throw new InvalidOperationException($"Roku cifra el canal {channelId} con DRM (Widevine): no se puede reproducir por el relay.");
        }

        return new ProviderStream(url, null, DateTimeOffset.UtcNow + StreamLifetime);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ProviderProgramme>> GetProgrammesAsync(HttpClient client, IReadOnlyList<ProviderChannel> channels, int hours, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var until = now.AddHours(hours);
        var days = Enumerable.Range(0, (int)Math.Ceiling(hours / 24.0) + 1).Select(d => now.UtcDateTime.Date.AddDays(d)).ToList();
        using var gate = new SemaphoreSlim(GuideParallelism);
        var tasks = channels.SelectMany(channel => days.Select(day => (channel.Id, day))).Select(async request =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var json = await ProviderHttp.GetAsync(client, GuideUrl(request.Id, request.day), null, cancellationToken).ConfigureAwait(false);
                return ParseProgrammes(json, request.Id);
            }
            catch (HttpRequestException)
            {
                return []; // un día o un canal sin guía no debe tirar la de los demás
            }
            finally
            {
                gate.Release();
            }
        });

        var all = await Task.WhenAll(tasks).ConfigureAwait(false);
        return all.SelectMany(static p => p).DistinctBy(static p => (p.ChannelId, p.Start)).Where(p => p.Stop > now && p.Start < until).ToList();
    }

    /// <summary>Lee los canales de <c>/api/v4/epg</c>: id de estación, nombre, número, logo y sus categorías temáticas.</summary>
    /// <param name="json">Respuesta JSON.</param>
    /// <returns>Los canales.</returns>
    internal static List<ProviderChannel> ParseChannels(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var genres = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var category in ProviderJson.Items(root, "categoryMapping"))
        {
            var title = ProviderJson.Str(category, "title");
            if (title is null || !string.Equals(ProviderJson.Str(category, "type"), "Genre", StringComparison.Ordinal) || GenericCategories.Contains(title))
            {
                continue;
            }

            foreach (var id in ProviderJson.Items(category, "collectionIds").Where(static i => i.ValueKind == JsonValueKind.String).Select(static i => i.GetString()!))
            {
                if (!genres.TryGetValue(id, out var list))
                {
                    genres[id] = list = [];
                }

                list.Add(title);
            }
        }

        var result = new List<ProviderChannel>();
        foreach (var collection in ProviderJson.Items(root, "collections"))
        {
            var href = ProviderJson.Str(ProviderJson.Obj(collection, "meta"), "href");
            var station = ProviderJson.Obj(ProviderJson.Obj(collection, "features"), "station");
            var name = ProviderJson.Str(station, "title") ?? ProviderJson.Str(station, "shortName");
            var match = href is null ? null : StationId.Match(href);
            if (match is not { Success: true } || name is null)
            {
                continue;
            }

            var id = match.Groups[1].Value;
            var images = ProviderJson.Obj(station, "imageMap");
            var logo = ProviderJson.Str(ProviderJson.Obj(images, "epgLogoDark"), "path")
                ?? ProviderJson.Str(ProviderJson.Obj(images, "epgLogo"), "path")
                ?? ProviderJson.Str(ProviderJson.Obj(images, "liveHudLogo"), "path");
            var number = int.TryParse(ProviderJson.Str(station, "displayNumber"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : (int?)null;
            var group = genres.TryGetValue(id, out var titles) ? string.Join(" / ", titles) : null;
            result.Add(new ProviderChannel(id, name, number, logo, group, null, null));
        }

        return result;
    }

    /// <summary>Lee un día de guía de un canal (<c>/api/v4/epg/{id}</c>).</summary>
    /// <param name="json">Respuesta JSON.</param>
    /// <param name="channelId">Id de la estación.</param>
    /// <returns>Los programas.</returns>
    internal static List<ProviderProgramme> ParseProgrammes(string json, string channelId)
    {
        var result = new List<ProviderProgramme>();
        using var document = JsonDocument.Parse(json);
        foreach (var item in ProviderJson.Items(document.RootElement, "view"))
        {
            var content = ProviderJson.Obj(item, "content");
            var slot = ProviderJson.Items(content, "otaOptions").FirstOrDefault();
            if (ProviderJson.Long(slot, "start") is not { } start || ProviderJson.Long(slot, "end") is not { } end || end <= start)
            {
                continue;
            }

            var title = ProviderJson.Str(content, "title");
            var series = ProviderJson.Str(ProviderJson.Obj(content, "series"), "title");
            result.Add(new ProviderProgramme(
                channelId,
                DateTimeOffset.FromUnixTimeSeconds(start),
                DateTimeOffset.FromUnixTimeSeconds(end),
                series ?? title ?? "Sin título",
                series is not null && !string.Equals(series, title, StringComparison.Ordinal) ? title : null,
                ProviderJson.Str(content, "description") ?? ProviderJson.Str(ProviderJson.Obj(ProviderJson.Obj(content, "descriptions"), "100"), "text"),
                null,
                ProviderJson.Str(ProviderJson.Obj(ProviderJson.Obj(content, "imageMap"), "gridEpg"), "path")));
        }

        return result;
    }

    /// <summary>Lee la respuesta de <c>/api/v3/playback</c>: la lista maestra, o <c>null</c> si el canal va con DRM.</summary>
    /// <param name="json">Respuesta JSON.</param>
    /// <returns>Dirección de la lista maestra, o <c>null</c> con DRM.</returns>
    internal static string? ParsePlayback(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var video = ProviderJson.Items(ProviderJson.Obj(root, "playbackMedia"), "videos").FirstOrDefault();
        if (ProviderJson.Obj(video, "drmParams").ValueKind == JsonValueKind.Object)
        {
            return null;
        }

        return ProviderJson.Str(root, "url") ?? ProviderJson.Str(video, "url")
            ?? throw new InvalidOperationException("Roku no entregó la dirección del canal.");
    }

    private static string GuideUrl(string stationId, DateTime day)
        => $"{Site}/api/v4/epg/{stationId}?tpl_date={day:yyyy-MM-dd}&tpl_hour=0&include=seasonNumber,episodeNumber,description,descriptions,title,imageMap.gridEpg,series.title&expand=series";

    // Una sesión anónima de la web: las cookies que pone la página de un canal y el token CSRF que lleva su HTML.
    private static async Task<IReadOnlyDictionary<string, string>> SessionAsync(HttpClient client, string stationId, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Site + "/watch/" + Uri.EscapeDataString(stationId));
        request.Headers.TryAddWithoutValidation("User-Agent", ProviderHttp.UserAgent);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var html = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var token = Csrf.Match(html);
        if (!token.Success)
        {
            throw new InvalidOperationException("Roku cambió su página: no se encontró el token de la sesión.");
        }

        var cookies = response.Headers.TryGetValues("Set-Cookie", out var values)
            ? string.Join("; ", values.Select(static v => v.Split(';')[0]))
            : string.Empty;
        var headers = new Dictionary<string, string>(StringComparer.Ordinal) { ["csrf-token"] = token.Groups[1].Value };
        if (cookies.Length > 0)
        {
            headers["Cookie"] = cookies;
        }

        return headers;
    }

    // Pide la reproducción de un canal y anota si va con DRM. Devuelve la lista maestra, o null con DRM.
    private async Task<string?> PlaybackAsync(HttpClient client, IReadOnlyDictionary<string, string> session, string stationId, CancellationToken cancellationToken)
    {
        var detail = Site + "/api/v2/homescreen/content/" + Uri.EscapeDataString($"https://content.sr.roku.com/content/v1/roku-trc/{stationId}?expand=viewOptions&include=title,viewOptions");
        string playId;
        using (var document = JsonDocument.Parse(await ProviderHttp.GetAsync(client, detail, session, cancellationToken).ConfigureAwait(false)))
        {
            playId = ProviderJson.Str(ProviderJson.Items(document.RootElement, "viewOptions").FirstOrDefault(), "playId")
                ?? throw new InvalidOperationException($"Roku no ofrece el canal {stationId} en este país.");
        }

        var body = JsonSerializer.Serialize(new { rokuId = stationId, playId, mediaFormat = "m3u", drmType = "widevine", quality = "fhd", bifUrl = (string?)null, adPolicyId = string.Empty, providerId = "rokuavod" });
        var url = ParsePlayback(await ProviderHttp.PostAsync(client, Site + "/api/v3/playback", body, "application/json", session, cancellationToken).ConfigureAwait(false));
        _hidden[stationId] = (url is null, DateTimeOffset.UtcNow);
        return url;
    }
}
