using Jellyfin.Plugin.JellyTuner.Services;

/// <summary>
/// That's Rock (720p) se veía siempre en 480p: el relay colapsaba el master a la variante ≤ 2.8 Mbps. Ahora un canal FAST recibe un
/// master con sus calidades hasta 1080p, la de arranque primero, para que el ABR del reproductor suba solo. Nunca 4K.
/// </summary>
internal static class AdaptiveMasterRegression
{
    private const string Base = "https://lightning-now90s-samsungnz.amagi.tv/";

    internal static void Run()
    {
        // Master real del canal (2026-12-01) más una variante 4K y una pista de audio, para comprobar el tope y las pistas.
        const string master = """
            #EXTM3U
            #EXT-X-VERSION:3
            #EXT-X-INDEPENDENT-SEGMENTS
            #EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="aud",LANGUAGE="es",NAME="Español",DEFAULT=YES,URI="audio_es.m3u8"
            #EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="other",LANGUAGE="en",NAME="English",URI="audio_other.m3u8"
            #EXT-X-STREAM-INF:BANDWIDTH=1020800,AVERAGE-BANDWIDTH=985600,CODECS="avc1.77.30,mp4a.40.2",RESOLUTION=640x360,FRAME-RATE=25.000,AUDIO="aud"
            playlist360p.m3u8
            #EXT-X-STREAM-INF:BANDWIDTH=1249600,AVERAGE-BANDWIDTH=1205600,CODECS="avc1.77.30,mp4a.40.2",RESOLUTION=848x480,FRAME-RATE=25.000,AUDIO="aud"
            playlist480p.m3u8
            #EXT-X-STREAM-INF:BANDWIDTH=3801600,AVERAGE-BANDWIDTH=3660800,CODECS="avc1.64001f,mp4a.40.2",RESOLUTION=1280x720,FRAME-RATE=25.000,AUDIO="aud"
            playlist720p.m3u8
            #EXT-X-STREAM-INF:BANDWIDTH=4716800,AVERAGE-BANDWIDTH=4540800,CODECS="avc1.640028,mp4a.40.2",RESOLUTION=1920x1080,FRAME-RATE=25.000,AUDIO="aud"
            playlist1080.m3u8
            #EXT-X-STREAM-INF:BANDWIDTH=16000000,CODECS="avc1.640033,mp4a.40.2",RESOLUTION=3840x2160,FRAME-RATE=25.000,AUDIO="aud"
            playlist2160.m3u8
            """;

        Check(HlsRewriterService.TryBuildAdaptiveMaster(master, Base + "playlist.m3u8", Base + "playlist480p.m3u8", out var adaptive), "un master con varias calidades da un master adaptativo");
        var variants = adaptive.Split('\n').Select(static l => l.Trim()).Where(static l => l.StartsWith("https://", StringComparison.Ordinal)).ToList();
        Check(variants.SequenceEqual(new[] { "playlist480p.m3u8", "playlist360p.m3u8", "playlist720p.m3u8", "playlist1080.m3u8" }.Select(static v => Base + v)),
            "arranca en la variante ligera elegida y sigue de menor a mayor: " + string.Join(", ", variants));
        Check(!adaptive.Contains("2160", StringComparison.Ordinal), "nunca 4K");
        Check(adaptive.Contains("GROUP-ID=\"aud\"", StringComparison.Ordinal) && !adaptive.Contains("GROUP-ID=\"other\"", StringComparison.Ordinal),
            "conserva solo las pistas de audio que usan las calidades");

        const string single = "#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=1249600,RESOLUTION=848x480\nplaylist480p.m3u8\n";
        Check(!HlsRewriterService.TryBuildAdaptiveMaster(single, Base + "playlist.m3u8", Base + "playlist480p.m3u8", out _), "una sola calidad no cambia nada");

        Console.WriteLine("PASS: master adaptativo FAST (arranque ligero primero, sube hasta 1080p, sin 4K, pistas de audio conservadas).");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
