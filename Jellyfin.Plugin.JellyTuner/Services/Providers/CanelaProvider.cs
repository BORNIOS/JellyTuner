using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.JellyTuner.Services.Providers;

/// <summary>
/// Canales en vivo de Canela TV (canela.tv). La guía es pública y trae la lista de canales de la región que la IP declara
/// (MX/LatAm y EE. UU. tienen catálogos e ids distintos). La dirección de reproducción la entrega su servicio de autorización a un
/// "dispositivo" anónimo, igual que a la web: credenciales públicas de la web, registro del dispositivo y un JWT HS256 firmado con el
/// secreto que el propio servidor entrega. El resultado es una lista HLS de Amagi sin DRM ni token propio (los anuncios van insertados).
/// </summary>
internal sealed class CanelaProvider : IChannelProvider
{
    private const string Catalog = "https://catalog-service-cdn.cms.api.canela.tv/content/epg";
    private const string ChannelRecord = "https://data-store-cdn.cms.api.canela.tv/content/urn/resource/catalog/channel/";
    private const string OAuth = "https://auth-platform.edge.api.canela.tv/oauth2/token";
    private const string Geo = "https://geo-loc.edge.api.canela.tv/device/location/lookup";
    private const string Access = "https://auth-gw.edge.api.canela.tv/platform/access/token";
    private const string Register = "https://device-register-service.edge.api.canela.tv/device/app/register";
    private const string Authorize = "https://playback-auth-service.edge.api.canela.tv/media/content/authorize";
    private const string LogoBase = "https://image-resizer-cloud-cdn.cms.api.canela.tv/image/";
    private const string ClientId = "canela-canela-web";

    // Credenciales públicas que la web de Canela lleva en su código; no son de ninguna cuenta.
    private const string WebCredentials = "client_id=webclient-ui-app&client_secret=59b587d5-efe2-481f-a687-51042bb87bad&grant_type=client_credentials&audience=edge-service&scope=offline%20openid";

    // La guía publica unas 26 h hacia adelante; la web la pide en ventanas de 12 h.
    private static readonly TimeSpan GuideWindow = TimeSpan.FromHours(12);

    // La lista maestra de Amagi no caduca (la sesión la abre cada petición): se reutiliza para no autorizar en cada reproducción.
    // shortcut: no se invalida si Amagi cambia la dirección antes de 6 h; si pasa, invalidar la entrada al fallar la sesión de relay.
    private static readonly TimeSpan StreamCache = TimeSpan.FromHours(6);

    private readonly ConcurrentDictionary<string, (string Url, DateTimeOffset At)> _streams = new(StringComparer.Ordinal);

    /// <inheritdoc/>
    public string Id => "canela";

    /// <inheritdoc/>
    public string Name => "Canela TV";

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ProviderChannel>> ListChannelsAsync(HttpClient client, CancellationToken cancellationToken)
    {
        var bearer = await BearerAsync(client, cancellationToken).ConfigureAwait(false);
        var region = await RegionAsync(client, bearer, cancellationToken).ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow;
        var json = await ProviderHttp.GetAsync(client, GuideUrl(now, now.AddHours(1), region), null, cancellationToken).ConfigureAwait(false);
        return ParseChannels(json, region);
    }

    /// <inheritdoc/>
    public async Task<ProviderStream> ResolveStreamAsync(string channelId, HttpClient client, CancellationToken cancellationToken)
    {
        if (_streams.TryGetValue(channelId, out var cached) && DateTimeOffset.UtcNow - cached.At < StreamCache)
        {
            return new ProviderStream(cached.Url, null, null);
        }

        var bearer = await BearerAsync(client, cancellationToken).ConfigureAwait(false);
        var region = await RegionAsync(client, bearer, cancellationToken).ConfigureAwait(false);
        var record = await ProviderHttp.GetAsync(client, ChannelRecord + Uri.EscapeDataString(channelId) + "?" + Query(region), null, cancellationToken).ConfigureAwait(false);
        string contentId;
        using (var document = JsonDocument.Parse(record))
        {
            contentId = ProviderJson.Str(ProviderJson.Obj(document.RootElement, "data"), "nu")
                ?? throw new InvalidOperationException($"Canela no publica el canal {channelId} en esta región ({region}).");
        }

        var headers = new Dictionary<string, string>(StringComparer.Ordinal) { ["Authorization"] = bearer, ["x-client-id"] = ClientId };
        var deviceId = Guid.NewGuid().ToString();
        var access = await ProviderHttp.PostAsync(client, Access, JsonSerializer.Serialize(new { deviceId, deviceName = "web" }), "application/json", headers, cancellationToken).ConfigureAwait(false);
        headers["x-authorization"] = DataField(access, "token");
        var registered = await ProviderHttp.PostAsync(client, Register, JsonSerializer.Serialize(new { uniqueId = deviceId }), "text/plain", headers, cancellationToken).ConfigureAwait(false);
        var deviceToken = DeviceToken(deviceId, Convert.FromBase64String(DataField(registered, "secret")), DateTimeOffset.UtcNow);
        headers["x-device-id"] = deviceToken;
        var body = JsonSerializer.Serialize(new
        {
            deviceName = "web",
            deviceId,
            contentId,
            contentTypeId = "live",
            catalogType = "channel",
            mediaFormat = "hls",
            drm = "none",
            delivery = "streaming",
            disableSsai = "false",
            playbackMode = "live",
            deviceManufacturer = "web",
            deviceModelName = "web",
            deviceModelNumber = "chrome",
            deviceOs = ProviderHttp.UserAgent,
            supportedAudioCodecs = "mp4a",
            supportedVideoCodecs = "avc,hevc,av01",
            deviceToken
        });
        var authorized = await ProviderHttp.PostAsync(client, Authorize, body, "application/json", headers, cancellationToken).ConfigureAwait(false);
        var url = CleanContentUrl(DataField(authorized, "contentUrl"));
        _streams[channelId] = (url, DateTimeOffset.UtcNow);
        return new ProviderStream(url, null, null);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ProviderProgramme>> GetProgrammesAsync(HttpClient client, IReadOnlyList<ProviderChannel> channels, int hours, CancellationToken cancellationToken)
    {
        var bearer = await BearerAsync(client, cancellationToken).ConfigureAwait(false);
        var region = await RegionAsync(client, bearer, cancellationToken).ConfigureAwait(false);
        var wanted = channels.Select(static c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var now = DateTimeOffset.UtcNow;
        var until = now.AddHours(hours);
        var result = new List<ProviderProgramme>();
        for (var from = now.AddHours(-1); from < until; from += GuideWindow)
        {
            var json = await ProviderHttp.GetAsync(client, GuideUrl(from, from + GuideWindow, region), null, cancellationToken).ConfigureAwait(false);
            var batch = ParseProgrammes(json).Where(p => wanted.Contains(p.ChannelId)).ToList();
            if (batch.Count == 0)
            {
                break; // fin de lo publicado (~26 h)
            }

            result.AddRange(batch);
        }

        // Las ventanas se solapan en el programa que cruza el corte.
        return result.DistinctBy(static p => (p.ChannelId, p.Start)).Where(p => p.Stop > now && p.Start < until).ToList();
    }

    /// <summary>Lee los canales de la guía (cada canal trae su id, nombres por idioma y programación).</summary>
    /// <param name="json">Respuesta de <c>content/epg</c>.</param>
    /// <param name="region">Región del catálogo (mx, us…).</param>
    /// <returns>Los canales.</returns>
    internal static List<ProviderChannel> ParseChannels(string json, string? region)
    {
        var result = new List<ProviderChannel>();
        using var document = JsonDocument.Parse(json);
        foreach (var channel in ProviderJson.Items(document.RootElement, "data"))
        {
            var id = ProviderJson.Str(channel, "cid");
            var name = Localized(channel, "lon");
            if (id is null || name is null)
            {
                continue;
            }

            result.Add(new ProviderChannel(id, name, null, LogoBase + id + "/0-1x1.jpg?width=300", null, null, region?.ToUpperInvariant()));
        }

        return result;
    }

    /// <summary>Lee la programación de la guía.</summary>
    /// <param name="json">Respuesta de <c>content/epg</c>.</param>
    /// <returns>Los programas de todos los canales.</returns>
    internal static List<ProviderProgramme> ParseProgrammes(string json)
    {
        var result = new List<ProviderProgramme>();
        using var document = JsonDocument.Parse(json);
        foreach (var channel in ProviderJson.Items(document.RootElement, "data"))
        {
            var id = ProviderJson.Str(channel, "cid");
            if (id is null)
            {
                continue;
            }

            foreach (var airing in ProviderJson.Items(channel, "airing"))
            {
                if (!DateTimeOffset.TryParse(ProviderJson.Str(airing, "sc_st_dt"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var start)
                    || !DateTimeOffset.TryParse(ProviderJson.Str(airing, "sc_ed_dt"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var stop)
                    || stop <= start)
                {
                    continue;
                }

                var programme = ProviderJson.Obj(airing, "pgm");
                result.Add(new ProviderProgramme(
                    id,
                    start,
                    stop,
                    Localized(programme, "lon") ?? "Sin título",
                    Localized(programme, "loepn"),
                    Localized(programme, "lold") ?? Localized(programme, "lod"),
                    null,
                    null));
            }
        }

        return result;
    }

    /// <summary>Quita de la lista maestra los parámetros que la web rellena (<c>~did~</c>, <c>~app_bundle~</c>…); sin ellos Amagi responde igual.</summary>
    /// <param name="contentUrl">Dirección que entrega la autorización.</param>
    /// <returns>La dirección sin marcadores.</returns>
    internal static string CleanContentUrl(string contentUrl)
    {
        var q = contentUrl.IndexOf('?', StringComparison.Ordinal);
        if (q < 0)
        {
            return contentUrl;
        }

        var kept = contentUrl[(q + 1)..].Split('&').Where(static p => p.Length > 0 && !p.Contains('~', StringComparison.Ordinal));
        var query = string.Join('&', kept);
        return query.Length == 0 ? contentUrl[..q] : contentUrl[..q] + "?" + query;
    }

    /// <summary>JWT HS256 del dispositivo que pide la autorización (válido 30 s), firmado con el secreto que dio el registro.</summary>
    /// <param name="deviceId">Id del dispositivo registrado.</param>
    /// <param name="secret">Secreto del registro, ya decodificado.</param>
    /// <param name="now">Instante de emisión.</param>
    /// <returns>El token.</returns>
    internal static string DeviceToken(string deviceId, byte[] secret, DateTimeOffset now)
    {
        var iat = now.ToUnixTimeSeconds();
        var unsigned = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new { alg = "HS256", typ = "JWT" }))
            + "." + Base64Url(JsonSerializer.SerializeToUtf8Bytes(new { deviceId, aud = "playback-auth-service", iat, exp = iat + 30 }));
        return unsigned + "." + Base64Url(HMACSHA256.HashData(secret, Encoding.ASCII.GetBytes(unsigned)));
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    // Nombre en español latino si lo hay; si no, el primero.
    private static string? Localized(JsonElement element, string name)
    {
        var items = ProviderJson.Items(element, name).ToList();
        var spanish = items.FirstOrDefault(static i => ProviderJson.Str(i, "lang") is { } lang && lang.StartsWith("es", StringComparison.OrdinalIgnoreCase));
        return ProviderJson.Str(spanish.ValueKind == JsonValueKind.Object ? spanish : items.FirstOrDefault(), "n") is { Length: > 0 } text ? text : null;
    }

    private static string DataField(string json, string name)
    {
        using var document = JsonDocument.Parse(json);
        var why = ProviderJson.Str(ProviderJson.Obj(document.RootElement, "header"), "message") ?? "respuesta inesperada";
        return ProviderJson.Str(ProviderJson.Obj(document.RootElement, "data"), name)
            ?? throw new InvalidOperationException($"Canela no devolvió '{name}': {why}.");
    }

    private static string Query(string region) => $"reg={Uri.EscapeDataString(region)}&acl=en&dt=web&ipr=true&client={ClientId}&pf=main";

    private static string GuideUrl(DateTimeOffset from, DateTimeOffset to, string region)
        => $"{Catalog}?start={from.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}&end={to.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}&{Query(region)}&locale=es-419";

    private static async Task<string> BearerAsync(HttpClient client, CancellationToken cancellationToken)
    {
        var json = await ProviderHttp.PostFormAsync(client, OAuth, WebCredentials, null, cancellationToken).ConfigureAwait(false);
        using var document = JsonDocument.Parse(json);
        return "Bearer " + (ProviderJson.Str(document.RootElement, "access_token") ?? throw new InvalidOperationException("Canela no entregó el token público de la web."));
    }

    // La región del catálogo es el país que Canela ve en la IP (mx, us…); la web la pasa como reg=. Sin respuesta se asume us.
    private static async Task<string> RegionAsync(HttpClient client, string bearer, CancellationToken cancellationToken)
    {
        try
        {
            var json = await ProviderHttp.GetAsync(client, Geo, new Dictionary<string, string>(StringComparer.Ordinal) { ["Authorization"] = bearer, ["x-client-id"] = ClientId }, cancellationToken).ConfigureAwait(false);
            using var document = JsonDocument.Parse(json);
            return ProviderJson.Str(ProviderJson.Obj(document.RootElement, "data"), "country")?.ToLowerInvariant() ?? "us";
        }
        catch (HttpRequestException)
        {
            return "us";
        }
    }
}
