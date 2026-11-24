using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.JellyTuner.Models;

namespace Jellyfin.Plugin.JellyTuner.Services.Providers;

/// <summary>
/// Una cuenta de portal MAC (Stalker/Ministra), hablándole como un decodificador MAG o STBEmu: handshake para obtener un token
/// de sesión, <c>get_profile</c> para registrar el aparato, catálogo por categorías y un <c>create_link</c> por cada apertura del
/// canal. El portal entrega un flujo MPEG-TS continuo: no hay ventanas HLS ni tokens que renovar a mitad de la reproducción; si se
/// corta, se pide otro enlace. Mientras alguien ve un canal se manda el latido (watchdog) que espera el portal.
/// </summary>
internal sealed class StalkerProvider : ICategorizedProvider, IContinuousTsProvider, IDisposable
{
    private const string UserAgent = "Mozilla/5.0 (QtEmbedded; U; Linux; C) AppleWebKit/533.3 (KHTML, like Gecko) MAG200 stbapp ver: 2 rev: 250 Safari/533.3";
    private const int Parallelism = 4;

    // Cada panel publica su API en una de estas rutas; se prueba en orden y se recuerda la que respondió.
    private static readonly string[] Endpoints = ["/server/load.php", "/portal.php", "/stalker_portal/server/load.php"];
    private static readonly TimeSpan SessionLifetime = TimeSpan.FromMinutes(50);

    // El portal da por muerto al aparato tras watchdog_timeout (~20 min en los portales probados): se late bastante antes.
    private static readonly TimeSpan WatchdogEvery = TimeSpan.FromMinutes(4);

    // Cliente propio sin contenedor de cookies: la MAC viaja en la cabecera Cookie y un contenedor la descartaría.
    private static readonly HttpClient Http = new(new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = true, MaxAutomaticRedirections = 10 })
    {
        Timeout = TimeSpan.FromSeconds(30)
    };

    private readonly SemaphoreSlim _authLock = new(1, 1);
    private readonly object _watchdogLock = new();
    private readonly ConcurrentDictionary<string, string> _categoryTitles = new(StringComparer.Ordinal);
    private Timer? _watchdog;
    private string? _token;
    private string? _endpoint;
    private DateTimeOffset _authAt;
    private int _viewers;

    /// <summary>
    /// Initializes a new instance of the <see cref="StalkerProvider"/> class.
    /// </summary>
    /// <param name="portal">Cuenta del portal.</param>
    public StalkerProvider(StalkerPortal portal)
    {
        Portal = portal;
        BaseUrl = NormalizeBaseUrl(portal.Url);

        // El watchdog se crea solo al primer espectador (ver BeginViewing): una instancia que ConcurrentDictionary.GetOrAdd construya
        // y descarte bajo contención nunca arranca un timer, así que no queda un timer huérfano latiendo.
    }

    /// <summary>Gets la cuenta del portal.</summary>
    internal StalkerPortal Portal { get; }

    /// <summary>Gets la raíz del portal (sin <c>/c/</c>).</summary>
    internal string BaseUrl { get; }

    /// <inheritdoc/>
    public string Id => ProviderId(Portal.Id);

    /// <inheritdoc/>
    public string Name => string.IsNullOrWhiteSpace(Portal.Name) ? "Portal " + new Uri(BaseUrl).Host : Portal.Name;

    /// <inheritdoc/>
    public bool ReopenPerConnection => true;

    /// <summary>Id de proveedor de una cuenta (lo guardan los canales importados en <c>jtv-provider://stb-…</c>).</summary>
    /// <param name="portalId">Id de la cuenta.</param>
    /// <returns>El id de proveedor.</returns>
    internal static string ProviderId(string portalId) => "stb-" + portalId.ToLowerInvariant();

    /// <summary>Raíz del portal a partir de la dirección que da el proveedor (<c>http://host/c/</c>, <c>…/stalker_portal/c/</c>, <c>…/portal.php</c>).</summary>
    /// <param name="url">Dirección del portal.</param>
    /// <returns>La raíz, sin barra final.</returns>
    internal static string NormalizeBaseUrl(string url)
    {
        var value = (url ?? string.Empty).Trim();
        if (!value.Contains("://", StringComparison.Ordinal))
        {
            value = "http://" + value;
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            throw new ArgumentException("La dirección del portal no es válida.", nameof(url));
        }

        var path = uri.AbsolutePath.TrimEnd('/');
        foreach (var suffix in new[] { "/server/load.php", "/portal.php", "/c" })
        {
            if (path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                path = path[..^suffix.Length];
                break;
            }
        }

        if (path.EndsWith("/stalker_portal", StringComparison.OrdinalIgnoreCase))
        {
            path = path[..^"/stalker_portal".Length];
        }

        return uri.GetLeftPart(UriPartial.Authority) + path.TrimEnd('/');
    }

    /// <summary>Normaliza una MAC a <c>00:1A:79:XX:XX:XX</c>.</summary>
    /// <param name="mac">MAC en cualquier formato (con <c>:</c>, <c>-</c> o sin separadores).</param>
    /// <returns>La MAC normalizada.</returns>
    internal static string NormalizeMac(string mac)
    {
        var value = (mac ?? string.Empty).Trim();
        var hex = new string(value.Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();
        if (hex.Length != 12 || value.Any(c => !Uri.IsHexDigit(c) && c is not (':' or '-' or '.')))
        {
            throw new ArgumentException("La MAC debe tener 12 dígitos hexadecimales (00:1A:79:…).", nameof(mac));
        }

        return string.Join(':', Enumerable.Range(0, 6).Select(i => hex.Substring(i * 2, 2)));
    }

    /// <summary>
    /// Cuenta a la reproducción de un canal: mientras haya alguna, el portal recibe su latido. Se libera al terminar de ver.
    /// </summary>
    /// <returns>Lo que hay que liberar al terminar.</returns>
    public IDisposable BeginViewing()
    {
        // El timer late solo mientras hay espectadores: se crea al pasar de 0 a 1 y se apaga al volver a 0 (ver Viewing).
        if (Interlocked.Increment(ref _viewers) == 1)
        {
            lock (_watchdogLock)
            {
                _watchdog ??= new Timer(_ => _ = WatchdogTickAsync(), null, WatchdogEvery, WatchdogEvery);
            }
        }

        return new Viewing(this);
    }

    /// <summary>Comprueba la cuenta: abre sesión y lee su estado.</summary>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Vencimiento tal como lo da el portal y número de categorías.</returns>
    internal async Task<(string? Expires, int Categories)> CheckAsync(CancellationToken cancellationToken)
    {
        await EnsureSessionAsync(force: true, cancellationToken).ConfigureAwait(false);
        string? expires = null;
        try
        {
            var info = await CallAsync(new() { ["type"] = "account_info", ["action"] = "get_main_info" }, cancellationToken).ConfigureAwait(false);
            // Los paneles no se ponen de acuerdo: unos lo dan en end_date y otros (los de Xtream) en el campo "phone".
            expires = ProviderJson.Str(info, "end_date") ?? ProviderJson.Str(info, "phone");
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or JsonException)
        {
            // No todos los portales exponen el estado de la cuenta; no impide usarla.
        }

        var categories = await ListCategoriesAsync(Http, cancellationToken).ConfigureAwait(false);
        return (expires, categories.Count);
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<ProviderCategory>> ListCategoriesAsync(HttpClient client, CancellationToken cancellationToken)
        => WithSessionAsync<IReadOnlyList<ProviderCategory>>(
            async ct =>
            {
                var js = await CallAsync(new() { ["type"] = "itv", ["action"] = "get_genres" }, ct).ConfigureAwait(false);
                var result = new List<ProviderCategory>();
                foreach (var genre in js.ValueKind == JsonValueKind.Array ? js.EnumerateArray() : Enumerable.Empty<JsonElement>())
                {
                    var id = ProviderJson.Str(genre, "id");
                    var title = ProviderJson.Str(genre, "title");
                    // "*" es "Todos": abrirla bajaría el catálogo entero, justo lo que se quiere evitar.
                    if (id is null || title is null || id == "*")
                    {
                        continue;
                    }

                    _categoryTitles[id] = title;
                    result.Add(new ProviderCategory(id, title));
                }

                return result;
            },
            cancellationToken);

    /// <inheritdoc/>
    public Task<IReadOnlyList<ProviderChannel>> ListCategoryAsync(string categoryId, HttpClient client, CancellationToken cancellationToken)
        => WithSessionAsync<IReadOnlyList<ProviderChannel>>(
            async ct =>
            {
                var first = await PageAsync(categoryId, 1, ct).ConfigureAwait(false);
                var total = ProviderJson.Int(first, "total_items") ?? 0;
                var perPage = Math.Max(1, ProviderJson.Int(first, "max_page_items") ?? 14);
                var pages = (int)Math.Ceiling(total / (double)perPage);
                var channels = ParseChannels(first, categoryId);

                using var gate = new SemaphoreSlim(Parallelism);
                var rest = await Task.WhenAll(Enumerable.Range(2, Math.Max(0, pages - 1)).Select(async page =>
                {
                    await gate.WaitAsync(ct).ConfigureAwait(false);
                    try
                    {
                        return ParseChannels(await PageAsync(categoryId, page, ct).ConfigureAwait(false), categoryId);
                    }
                    finally
                    {
                        gate.Release();
                    }
                })).ConfigureAwait(false);

                return channels.Concat(rest.SelectMany(static p => p)).DistinctBy(static c => c.Id).ToList();
            },
            cancellationToken);

    /// <inheritdoc/>
    public Task<IReadOnlyList<ProviderChannel>> ListChannelsAsync(HttpClient client, CancellationToken cancellationToken)
        => WithSessionAsync<IReadOnlyList<ProviderChannel>>(
            async ct => ParseChannels(await CallAsync(new() { ["type"] = "itv", ["action"] = "get_all_channels" }, ct).ConfigureAwait(false), null),
            cancellationToken);

    /// <inheritdoc/>
    public Task<ProviderStream> ResolveStreamAsync(string channelId, HttpClient client, CancellationToken cancellationToken)
        => WithSessionAsync(
            async ct =>
            {
                // El cmd que trae la lista sale con "stream=" vacío al pasarlo a create_link (el flujo responde 405); la forma /ch/{id}_
                // es la que aceptan los portales.
                var js = await CallAsync(
                    new() { ["type"] = "itv", ["action"] = "create_link", ["cmd"] = $"ffmpeg http://localhost/ch/{channelId}_", ["series"] = string.Empty, ["forced_storage"] = "0", ["disable_ad"] = "0", ["download"] = "0" },
                    ct).ConfigureAwait(false);
                var cmd = ProviderJson.Str(js, "cmd") ?? string.Empty;
                var url = cmd.Split(' ', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? string.Empty;
                if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase) || url.Contains("stream=&", StringComparison.Ordinal))
                {
                    throw new InvalidOperationException($"El portal no entregó la dirección del canal {channelId}.");
                }

                return new ProviderStream(url, null, null);
            },
            cancellationToken);

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ProviderProgramme>> GetProgrammesAsync(HttpClient client, IReadOnlyList<ProviderChannel> channels, int hours, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var until = now.AddHours(hours);
        // La tabla del portal es por día de su propia zona horaria: se pide desde ayer para no perder lo que ya empezó.
        var days = Enumerable.Range(-1, (hours / 24) + 2).Select(d => now.AddDays(d).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).ToList();
        await EnsureSessionAsync(force: false, cancellationToken).ConfigureAwait(false);

        using var gate = new SemaphoreSlim(Parallelism);
        var all = await Task.WhenAll(channels.Select(async channel =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var programmes = new List<ProviderProgramme>();
                foreach (var day in days)
                {
                    programmes.AddRange(await DayAsync(channel.Id, day, cancellationToken).ConfigureAwait(false));
                }

                return programmes;
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or JsonException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                return []; // un canal sin guía no debe tirar la de los demás
            }
            finally
            {
                gate.Release();
            }
        })).ConfigureAwait(false);

        return all.SelectMany(static p => p)
            .Where(p => p.Stop > now && p.Start < until)
            .DistinctBy(static p => (p.ChannelId, p.Start))
            .ToList();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        StopWatchdog();
        _authLock.Dispose();
    }

    // Apaga el latido cuando el último espectador se va (o al liberar la cuenta): el timer no corre si nadie ve.
    private void StopWatchdog()
    {
        lock (_watchdogLock)
        {
            _watchdog?.Dispose();
            _watchdog = null;
        }
    }

    private async Task<List<ProviderProgramme>> DayAsync(string channelId, string day, CancellationToken cancellationToken)
    {
        var result = new List<ProviderProgramme>();
        for (var page = 1; page <= 20; page++)
        {
            var js = await CallAsync(new() { ["type"] = "epg", ["action"] = "get_simple_data_table", ["ch_id"] = channelId, ["date"] = day, ["p"] = page.ToString(CultureInfo.InvariantCulture) }, cancellationToken).ConfigureAwait(false);
            foreach (var item in ProviderJson.Items(js, "data"))
            {
                var start = ProviderJson.Long(item, "start_timestamp") ?? ParseLong(ProviderJson.Str(item, "start_timestamp"));
                var stop = ProviderJson.Long(item, "stop_timestamp") ?? ParseLong(ProviderJson.Str(item, "stop_timestamp"));
                if (start is null || stop is null || stop <= start)
                {
                    continue;
                }

                result.Add(new ProviderProgramme(
                    channelId,
                    DateTimeOffset.FromUnixTimeSeconds(start.Value),
                    DateTimeOffset.FromUnixTimeSeconds(stop.Value),
                    ProviderJson.Str(item, "name") ?? "Sin título",
                    null,
                    ProviderJson.Str(item, "descr"),
                    ProviderJson.Str(item, "category"),
                    null));
            }

            var total = ProviderJson.Int(js, "total_items") ?? 0;
            var perPage = Math.Max(1, ProviderJson.Int(js, "max_page_items") ?? 10);
            if (page * perPage >= total)
            {
                break;
            }
        }

        return result;
    }

    private Task<JsonElement> PageAsync(string categoryId, int page, CancellationToken cancellationToken)
        => CallAsync(new() { ["type"] = "itv", ["action"] = "get_ordered_list", ["genre"] = categoryId, ["p"] = page.ToString(CultureInfo.InvariantCulture), ["fav"] = "0", ["sortby"] = "number" }, cancellationToken);

    private List<ProviderChannel> ParseChannels(JsonElement js, string? categoryId)
    {
        var result = new List<ProviderChannel>();
        foreach (var item in ProviderJson.Items(js, "data"))
        {
            var id = ProviderJson.Str(item, "id");
            var name = ProviderJson.Str(item, "name");
            if (id is null || name is null)
            {
                continue;
            }

            var logo = ProviderJson.Str(item, "logo");
            var genre = categoryId ?? ProviderJson.Str(item, "tv_genre_id") ?? string.Empty;
            result.Add(new ProviderChannel(
                id,
                name,
                ProviderJson.Int(item, "number"),
                logo is not null && logo.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? logo : null,
                _categoryTitles.GetValueOrDefault(genre),
                null,
                null));
        }

        return result;
    }

    private async Task<T> WithSessionAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken)
    {
        await EnsureSessionAsync(force: false, cancellationToken).ConfigureAwait(false);
        try
        {
            return await operation(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or JsonException)
        {
            // El portal olvidó la sesión (reinicio, otro aparato con la misma MAC, token vencido): una sesión nueva y un reintento.
            PluginLog.Info($"[STB] {Name}: sesión rechazada ({ex.Message}); se abre otra.");
            await EnsureSessionAsync(force: true, cancellationToken).ConfigureAwait(false);
            return await operation(cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task EnsureSessionAsync(bool force, CancellationToken cancellationToken)
    {
        await _authLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!force && _token is not null && DateTimeOffset.UtcNow - _authAt < SessionLifetime)
            {
                return;
            }

            _token = null;
            Exception? last = null;
            foreach (var endpoint in _endpoint is null ? Endpoints : [_endpoint, .. Endpoints.Where(e => e != _endpoint)])
            {
                try
                {
                    var offered = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
                    var js = await CallAsync(endpoint, new() { ["type"] = "stb", ["action"] = "handshake", ["prehash"] = "0", ["token"] = offered }, null, cancellationToken).ConfigureAwait(false);
                    var token = ProviderJson.Str(js, "token");
                    if (token is null)
                    {
                        continue;
                    }

                    _endpoint = endpoint;
                    _token = token;
                    break;
                }
                catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or JsonException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
                {
                    last = ex;
                }
            }

            if (_token is null)
            {
                throw new InvalidOperationException("El portal no aceptó la conexión (handshake)." + (last is null ? string.Empty : " " + last.Message));
            }

            // Sin el perfil, muchos portales no devuelven canales ni enlaces.
            var profile = await CallAsync(
                new() { ["type"] = "stb", ["action"] = "get_profile", ["hd"] = "1", ["stb_type"] = "MAG250", ["sn"] = "0000000000000", ["num_banks"] = "2", ["image_version"] = "218", ["hw_version"] = "1.7-BD-00", ["not_valid_token"] = "0", ["auth_second_step"] = "1" },
                cancellationToken).ConfigureAwait(false);
            if (ProviderJson.Str(profile, "blocked") == "1")
            {
                _token = null;
                throw new InvalidOperationException("El portal tiene bloqueada esta MAC.");
            }

            _authAt = DateTimeOffset.UtcNow;
            PluginLog.Info($"[STB] {Name}: sesión abierta en {_endpoint}.");
        }
        finally
        {
            _authLock.Release();
        }
    }

    private Task<JsonElement> CallAsync(Dictionary<string, string> parameters, CancellationToken cancellationToken)
        => CallAsync(_endpoint ?? Endpoints[0], parameters, _token, cancellationToken);

    private async Task<JsonElement> CallAsync(string endpoint, Dictionary<string, string> parameters, string? token, CancellationToken cancellationToken)
    {
        var query = string.Join('&', parameters.Select(static p => p.Key + "=" + Uri.EscapeDataString(p.Value)));
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{BaseUrl}{endpoint}?{query}&JsHttpRequest=1-xml");
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        request.Headers.TryAddWithoutValidation("X-User-Agent", "Model: MAG250; Link: Ethernet");
        request.Headers.TryAddWithoutValidation("Referer", BaseUrl + "/c/");
        request.Headers.TryAddWithoutValidation("Cookie", $"mac={Uri.EscapeDataString(Portal.Mac)}; stb_lang=en; timezone=UTC;");
        if (token is not null)
        {
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
        }

        using var response = await Http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        using var document = JsonDocument.Parse(body);
        if (!document.RootElement.TryGetProperty("js", out var js) || js.ValueKind is JsonValueKind.False or JsonValueKind.Null)
        {
            throw new InvalidOperationException("Respuesta del portal sin datos.");
        }

        return js.Clone();
    }

    private async Task WatchdogTickAsync()
    {
        if (Volatile.Read(ref _viewers) == 0)
        {
            StopWatchdog(); // cubre la carrera: un timer que quedó tras irse el último espectador se apaga solo.
            return;
        }

        try
        {
            await WithSessionAsync(
                ct => CallAsync(new() { ["type"] = "watchdog", ["action"] = "get_events", ["init"] = "0", ["cur_play_type"] = "1", ["event_active_id"] = "0" }, ct),
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or JsonException or TaskCanceledException)
        {
            PluginLog.Warn($"[STB] {Name}: el latido falló: {ex.Message}");
        }
    }

    private static long? ParseLong(string? value)
        => long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : null;

    private sealed class Viewing(StalkerProvider provider) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0 && Interlocked.Decrement(ref provider._viewers) == 0)
            {
                provider.StopWatchdog();
            }
        }
    }
}
