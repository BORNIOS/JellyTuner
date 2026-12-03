using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.JellyTuner.Models;

namespace Jellyfin.Plugin.JellyTuner.Services.Providers;

/// <summary>
/// Una cuenta de Xtream Codes. El live se sirve por el relay <b>HLS</b> (<c>/live/usuario/clave/{id}.m3u8</c>): el origen redirige a un CDN
/// con token de ventana corta (~15-24 s). El relay pega al CDN reusando ese token mientras vive (≈3 renovaciones/min, sin saturar el
/// límite del proveedor) y re-resuelve el origen en cuanto el token muere. El catálogo se recorre por categorías
/// (<c>get_live_categories</c> / <c>get_live_streams</c>) y la guía sale de <c>get_short_epg</c>.
/// </summary>
internal sealed class XtreamProvider : ICategorizedProvider
{
    private const int Parallelism = 6;

    private static readonly HttpClient Http = new(new SocketsHttpHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 5 })
    {
        Timeout = TimeSpan.FromSeconds(30)
    };

    /// <summary>
    /// Initializes a new instance of the <see cref="XtreamProvider"/> class.
    /// </summary>
    /// <param name="account">Cuenta Xtream.</param>
    public XtreamProvider(XtreamAccount account)
    {
        Account = account;
        BaseUrl = NormalizeBaseUrl(account.Url);
    }

    /// <summary>Gets la cuenta.</summary>
    internal XtreamAccount Account { get; }

    /// <summary>Gets la raíz del servidor (sin barra final).</summary>
    internal string BaseUrl { get; }

    /// <inheritdoc/>
    public string Id => ProviderId(Account.Id);

    /// <inheritdoc/>
    public string Name => string.IsNullOrWhiteSpace(Account.Name) ? "Xtream " + new Uri(BaseUrl).Host : Account.Name;

    /// <summary>Id de proveedor de una cuenta (lo guardan los canales importados en <c>jtv-provider://xc-…</c>).</summary>
    /// <param name="xtreamId">Id corto de la cuenta (no es una credencial).</param>
    /// <returns>El id de proveedor.</returns>
    internal static string ProviderId(string xtreamId) => "xc-" + xtreamId.ToLowerInvariant();

    /// <summary>Raíz del servidor a partir de lo que pegue el administrador (una URL base, o un enlace <c>get.php</c>/<c>player_api.php</c>).</summary>
    /// <param name="url">Dirección o enlace.</param>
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
            throw new ArgumentException("La dirección del servidor no es válida.", nameof(url));
        }

        return uri.GetLeftPart(UriPartial.Authority);
    }

    /// <summary>Saca usuario y contraseña de un enlace <c>get.php</c>/<c>player_api.php</c> si los trae en la query.</summary>
    /// <param name="url">Enlace.</param>
    /// <param name="username">Usuario encontrado, o <c>null</c>.</param>
    /// <param name="password">Contraseña encontrada, o <c>null</c>.</param>
    internal static void TryExtractCredentials(string url, out string? username, out string? password)
    {
        username = password = null;
        if (Uri.TryCreate((url ?? string.Empty).Trim(), UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Query))
        {
            var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
            username = query["username"];
            password = query["password"];
        }
    }

    /// <summary>Comprueba la cuenta y devuelve su estado.</summary>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Vencimiento (si lo declara), conexiones máximas y número de categorías.</returns>
    internal async Task<(string? Expires, int? MaxConnections, int Categories)> CheckAsync(CancellationToken cancellationToken)
    {
        var info = await CallAsync(null, cancellationToken).ConfigureAwait(false);
        var user = ProviderJson.Obj(info, "user_info");
        if (ProviderJson.Str(user, "auth") == "0" || string.Equals(ProviderJson.Str(user, "status"), "Disabled", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("La cuenta no está activa (usuario, contraseña o vencimiento).");
        }

        string? expires = null;
        if (long.TryParse(ProviderJson.Str(user, "exp_date"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var exp) && exp > 0)
        {
            expires = DateTimeOffset.FromUnixTimeSeconds(exp).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        var categories = await ListCategoriesAsync(Http, cancellationToken).ConfigureAwait(false);
        return (expires, ProviderJson.Int(user, "max_connections"), categories.Count);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ProviderCategory>> ListCategoriesAsync(HttpClient client, CancellationToken cancellationToken)
    {
        var js = await CallAsync("get_live_categories", cancellationToken).ConfigureAwait(false);
        var result = new List<ProviderCategory>();
        foreach (var category in js.ValueKind == JsonValueKind.Array ? js.EnumerateArray() : Enumerable.Empty<JsonElement>())
        {
            var id = ProviderJson.Str(category, "category_id");
            var name = ProviderJson.Str(category, "category_name");
            if (id is not null && name is not null)
            {
                result.Add(new ProviderCategory(id, name));
            }
        }

        return result;
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ProviderChannel>> ListCategoryAsync(string categoryId, HttpClient client, CancellationToken cancellationToken)
        => ParseChannels(await CallAsync("get_live_streams&category_id=" + Uri.EscapeDataString(categoryId), cancellationToken).ConfigureAwait(false));

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ProviderChannel>> ListChannelsAsync(HttpClient client, CancellationToken cancellationToken)
        => ParseChannels(await CallAsync("get_live_streams", cancellationToken).ConfigureAwait(false));

    /// <inheritdoc/>
    public Task<ProviderStream> ResolveStreamAsync(string channelId, HttpClient client, CancellationToken cancellationToken)
        => Task.FromResult(new ProviderStream($"{BaseUrl}/live/{Uri.EscapeDataString(Account.Username)}/{Uri.EscapeDataString(Account.Password)}/{channelId}.m3u8", null, null));

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ProviderProgramme>> GetProgrammesAsync(HttpClient client, IReadOnlyList<ProviderChannel> channels, int hours, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var until = now.AddHours(hours);
        using var gate = new SemaphoreSlim(Parallelism);
        var all = await Task.WhenAll(channels.Select(async channel =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var js = await CallAsync("get_short_epg&stream_id=" + Uri.EscapeDataString(channel.Id) + "&limit=50", cancellationToken).ConfigureAwait(false);
                return ParseProgrammes(js, channel.Id);
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or JsonException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                return [];
            }
            finally
            {
                gate.Release();
            }
        })).ConfigureAwait(false);

        return all.SelectMany(static p => p).Where(p => p.Stop > now && p.Start < until).ToList();
    }

    private static List<ProviderChannel> ParseChannels(JsonElement js)
    {
        var result = new List<ProviderChannel>();
        foreach (var item in js.ValueKind == JsonValueKind.Array ? js.EnumerateArray() : Enumerable.Empty<JsonElement>())
        {
            var id = ProviderJson.Str(item, "stream_id");
            var name = ProviderJson.Str(item, "name");
            if (id is null || name is null)
            {
                continue;
            }

            var logo = ProviderJson.Str(item, "stream_icon");
            result.Add(new ProviderChannel(
                id,
                name,
                ProviderJson.Int(item, "num"),
                logo is not null && logo.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? logo : null,
                null,
                null,
                null));
        }

        return result;
    }

    private static List<ProviderProgramme> ParseProgrammes(JsonElement js, string channelId)
    {
        var result = new List<ProviderProgramme>();
        foreach (var item in ProviderJson.Items(js, "epg_listings"))
        {
            if (!long.TryParse(ProviderJson.Str(item, "start_timestamp"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var start)
                || !long.TryParse(ProviderJson.Str(item, "stop_timestamp"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var stop)
                || stop <= start)
            {
                continue;
            }

            result.Add(new ProviderProgramme(
                channelId,
                DateTimeOffset.FromUnixTimeSeconds(start),
                DateTimeOffset.FromUnixTimeSeconds(stop),
                Decode(ProviderJson.Str(item, "title")) ?? "Sin título",
                null,
                Decode(ProviderJson.Str(item, "description")),
                null,
                null));
        }

        return result;
    }

    // Xtream entrega título y descripción de la guía en Base64.
    private static string? Decode(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        try
        {
            return System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(value)).Trim();
        }
        catch (FormatException)
        {
            return value;
        }
    }

    /// <summary>Conexiones en uso y máximas de la cuenta. player_api no abre stream, así que no ocupa una conexión.</summary>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Conexiones activas y máximas (0 si la cuenta no lo declara).</returns>
    internal async Task<(int Active, int Max)> ConnectionsAsync(CancellationToken cancellationToken)
    {
        var user = ProviderJson.Obj(await CallAsync(null, cancellationToken).ConfigureAwait(false), "user_info");
        return (ProviderJson.Int(user, "active_cons") ?? 0, ProviderJson.Int(user, "max_connections") ?? 0);
    }

    private async Task<JsonElement> CallAsync(string? action, CancellationToken cancellationToken)
    {
        var url = $"{BaseUrl}/player_api.php?username={Uri.EscapeDataString(Account.Username)}&password={Uri.EscapeDataString(Account.Password)}"
            + (action is null ? string.Empty : "&action=" + action);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("User-Agent", Plugin.EffectiveUserAgent());
        using var response = await Http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        using var document = JsonDocument.Parse(body);
        return document.RootElement.Clone();
    }
}
