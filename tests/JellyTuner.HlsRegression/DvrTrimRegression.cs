using System.Text;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.JellyTuner.Services;
using Microsoft.Extensions.Logging.Abstractions;

/// <summary>
/// Latinus (Roku, producción 2026-12-02): en cada tanda de anuncios la lista supera la ventana y el relay la recorta. El recorte
/// subía #EXT-X-MEDIA-SEQUENCE pero no #EXT-X-DISCONTINUITY-SEQUENCE, así que una discontinuidad recortada hacía retroceder la cuenta,
/// hls.js asignaba los segmentos siguientes a la línea de tiempo anterior y la imagen se detenía mientras seguía descargando.
/// </summary>
internal static class DvrTrimRegression
{
    internal static void Run()
    {
        var relay = new HlsRewriterService(null!, null!, null!, null!, NullLogger<HlsRewriterService>.Instance);

        // 20 segmentos de 4 s (la ventana es de 15): se recortan 5. Discontinuidad antes del segmento 2 (recortado) y del 10 (conservado).
        var upstream = Playlist(withSequenceHeader: true, discontinuitiesBefore: [2, 10]);
        var output = relay.RewritePlaylistContent(upstream, "https://osm.example/variant/live_720.m3u8", "dvr-trim", "https://relay.example/JellyTuner");
        Check(Header(output, "MEDIA-SEQUENCE") == 1005, "el recorte de 5 segmentos sube la secuencia de medios");
        Check(LastSegmentContinuity(output) == LastSegmentContinuity(upstream), $"la línea de tiempo del último segmento es la del origen ({LastSegmentContinuity(upstream)}), no {LastSegmentContinuity(output)}");
        Check(Header(output, "DISCONTINUITY-SEQUENCE") == 2, "la discontinuidad recortada se suma al contador");

        // Sin cabecera de discontinuidades el contador parte de 0: si se recorta una, la lista debe declararla.
        var noHeader = Playlist(withSequenceHeader: false, discontinuitiesBefore: [3]);
        var noHeaderOut = relay.RewritePlaylistContent(noHeader, "https://osm.example/variant/live_720.m3u8", "dvr-trim-2", "https://relay.example/JellyTuner");
        Check(LastSegmentContinuity(noHeaderOut) == LastSegmentContinuity(noHeader), "sin cabecera también se conserva la línea de tiempo");

        // Sin discontinuidades recortadas no cambia nada del contador.
        var plain = Playlist(withSequenceHeader: true, discontinuitiesBefore: [12]);
        Check(Header(relay.RewritePlaylistContent(plain, "https://osm.example/variant/live_720.m3u8", "dvr-trim-3", "https://relay.example/JellyTuner"), "DISCONTINUITY-SEQUENCE") == 1,
            "si la discontinuidad queda dentro de la ventana el contador no cambia");

        // Lista real de Latinus en plena tanda de anuncios (producción, 11:43:35): 28 segmentos y 3 discontinuidades. El relay de
        // producción entregó la línea de tiempo 2 cuando Roku decía 4.
        var adBreak = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "providers", "roku-adbreak-variant.m3u8"));
        var adBreakOut = relay.RewritePlaylistContent(adBreak, "https://cdn.roku.example/session/live_720.m3u8", "dvr-trim-roku", "https://relay.example/JellyTuner");
        Check(LastSegmentContinuity(adBreak) == 4 && LastSegmentContinuity(adBreakOut) == 4,
            $"tanda de anuncios real de Roku: línea de tiempo del último segmento {LastSegmentContinuity(adBreakOut)} (origen {LastSegmentContinuity(adBreak)})");

        Console.WriteLine("PASS: recorte de ventana DVR conserva la línea de tiempo (discontinuidades recortadas suman al contador; tanda real de Roku).");
    }

    private static string Playlist(bool withSequenceHeader, int[] discontinuitiesBefore)
    {
        var sb = new StringBuilder("#EXTM3U\n#EXT-X-VERSION:6\n#EXT-X-TARGETDURATION:4\n#EXT-X-MEDIA-SEQUENCE:1000\n");
        if (withSequenceHeader)
        {
            sb.Append("#EXT-X-DISCONTINUITY-SEQUENCE:1\n");
        }

        for (var i = 0; i < 20; i++)
        {
            if (discontinuitiesBefore.Contains(i))
            {
                sb.Append("#EXT-X-DISCONTINUITY\n");
            }

            sb.Append("#EXTINF:4.0,\n").Append($"https://cdn.example/live_720_{i:D5}.ts\n");
        }

        return sb.ToString();
    }

    private static long Header(string playlist, string name)
        => Regex.Match(playlist, $@"#EXT-X-{name}:(\d+)", RegexOptions.None, TimeSpan.FromSeconds(1)) is { Success: true } m ? long.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : 0;

    // Continuidad (cc) del último segmento: contador de la cabecera + discontinuidades de la lista.
    private static long LastSegmentContinuity(string playlist)
        => Header(playlist, "DISCONTINUITY-SEQUENCE") + playlist.Split('\n').Count(static l => l.Trim() == "#EXT-X-DISCONTINUITY");

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
