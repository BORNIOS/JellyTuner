using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.JellyTuner.Services.Providers;

namespace Jellyfin.Plugin.JellyTuner.Services;

/// <summary>
/// Guía de la cableoperadora uruguaya TCC (la fuente que iptv-org usa para canales que ninguna guía por país trae: bitMe
/// Latin America, CGTN Español, DSports...). Su API da en JSON la programación de ~140 canales; se escribe en XMLTV para que
/// pase por el mismo emparejamiento que cualquier otra fuente.
/// </summary>
internal static class TccGuide
{
    /// <summary>Dirección con la que la guía figura entre las fuentes automáticas.</summary>
    internal const string Url = "https://www.tccvivo.com.uy/api/v1/navigation_filter/1575/filter/";

    /// <summary>Descarga 48 h de programación y la escribe en XMLTV.</summary>
    /// <param name="client">Cliente HTTP.</param>
    /// <param name="idsBySite">Id de canal de TCC → id de iptv-org (los canales que la base conoce salen con ese id).</param>
    /// <param name="path">Archivo de destino.</param>
    /// <param name="ct">Cancelación.</param>
    /// <returns>Una tarea que termina cuando el archivo está escrito.</returns>
    internal static async Task WriteAsync(HttpClient client, IReadOnlyDictionary<string, string> idsBySite, string path, CancellationToken ct)
    {
        var from = DateTimeOffset.UtcNow.AddHours(-3);
        var channels = new Dictionary<string, ProviderChannel>(StringComparer.Ordinal);
        var programmes = new List<ProviderProgramme>();
        for (var day = 0; day < 2; day++)
        {
            var start = from.AddDays(day);
            var url = $"{Url}?cable_operator=1&emission_start={start:yyyy-MM-ddTHH:00:00}Z&emission_end={start.AddDays(1):yyyy-MM-ddTHH:00:00}Z&format=json";
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using (stream.ConfigureAwait(false))
            {
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
                Parse(doc.RootElement, idsBySite, channels, programmes);
            }
        }

        ProviderGuideWriter.Write(path, channels.Values.ToList(), programmes.DistinctBy(static p => (p.ChannelId, p.Start)));
    }

    /// <summary>Lee una respuesta de la API.</summary>
    /// <param name="root">Respuesta (objeto con <c>results</c>).</param>
    /// <param name="idsBySite">Id de TCC → id de iptv-org.</param>
    /// <param name="channels">Canales leídos (se completan).</param>
    /// <param name="programmes">Programas leídos (se completan).</param>
    internal static void Parse(JsonElement root, IReadOnlyDictionary<string, string> idsBySite, Dictionary<string, ProviderChannel> channels, List<ProviderProgramme> programmes)
    {
        if (!root.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var channel in results.EnumerateArray())
        {
            var siteId = channel.TryGetProperty("id", out var idValue) ? idValue.ToString() : string.Empty;
            var name = CleanName(Str(channel, "name"));
            if (siteId.Length == 0 || name.Length == 0 || (channel.TryGetProperty("is_adult", out var adult) && adult.ValueKind == JsonValueKind.True))
            {
                continue;
            }

            // TCC repite canales con el mismo nombre ("DSports HD" y "Dsports HD"): dos canales iguales empatan al emparejar por
            // nombre y el emparejador descarta los empates. Sin id de iptv-org, el id sale del nombre y los repetidos son uno solo.
            var id = idsBySite.TryGetValue(siteId, out var iptvOrgId) ? iptvOrgId : "tcc-" + Identity.NameMatcher.Normalize(name).Replace(' ', '-');
            channels.TryAdd(id, new ProviderChannel(id, name, null, Logo(channel), null, null, null));
            if (!channel.TryGetProperty("events", out var events) || events.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var e in events.EnumerateArray())
            {
                if (!DateTimeOffset.TryParse(Str(e, "emission_start"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var start)
                    || !DateTimeOffset.TryParse(Str(e, "emission_end"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var stop)
                    || stop <= start)
                {
                    continue;
                }

                var spanish = e.TryGetProperty("localized", out var loc) && loc.ValueKind == JsonValueKind.Array
                    ? loc.EnumerateArray().FirstOrDefault(static l => Str(l, "language") == "es")
                    : default;
                var title = spanish.ValueKind == JsonValueKind.Object ? Str(spanish, "title") : string.Empty;
                title = title.Length > 0 ? title : Str(e, "original_title");
                if (title.Length == 0)
                {
                    continue;
                }

                var description = spanish.ValueKind == JsonValueKind.Object ? Str(spanish, "description") : string.Empty;
                programmes.Add(new ProviderProgramme(id, start, stop, title, null, description.Length > 0 ? description : null, Genre(e), Image(e)));
            }
        }
    }

    // "[Live] bitMe HD" → "bitMe HD".
    private static string CleanName(string name)
        => name.StartsWith('[') && name.IndexOf(']', StringComparison.Ordinal) is var end and > 0 ? name[(end + 1)..].Trim() : name.Trim();

    private static string Str(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : string.Empty;

    private static string? Genre(JsonElement e)
    {
        if (!e.TryGetProperty("genres", out var genres) || genres.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var genre in genres.EnumerateArray())
        {
            var spanish = genre.TryGetProperty("localized", out var loc) && loc.ValueKind == JsonValueKind.Array
                ? loc.EnumerateArray().Select(static l => Str(l, "language") == "es" ? Str(l, "name") : string.Empty).FirstOrDefault(static n => n.Length > 0)
                : null;
            if (!string.IsNullOrEmpty(spanish))
            {
                return spanish;
            }
        }

        return null;
    }

    private static string? Image(JsonElement e) => FirstImage(e, null);

    private static string? Logo(JsonElement channel) => FirstImage(channel, "NET") ?? FirstImage(channel, null);

    // Las imágenes vienen sin esquema ("//zpapi.zetatv.com.uy/media/...").
    private static string? FirstImage(JsonElement e, string? type)
    {
        if (!e.TryGetProperty("images", out var images) || images.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var image in images.EnumerateArray())
        {
            if (type is not null && Str(image, "type") != type)
            {
                continue;
            }

            var file = image.TryGetProperty("image_media", out var media) ? Str(media, "file") : string.Empty;
            if (file.StartsWith("//", StringComparison.Ordinal))
            {
                return "https:" + file;
            }

            if (file.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                return file;
            }
        }

        return null;
    }
}
