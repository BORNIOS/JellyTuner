using Jellyfin.Plugin.JellyTuner.Services.Providers;

/// <summary>Los portales MAC se escriben de muchas formas: todas deben llevar a la misma raíz y la misma MAC.</summary>
internal static class StalkerRegression
{
    internal static void Run()
    {
        foreach (var url in new[] { "http://195.0.0.1:80/c/", "http://195.0.0.1:80/c", "http://195.0.0.1:80/", "195.0.0.1:80/c/", "http://195.0.0.1:80/portal.php", "http://195.0.0.1:80/server/load.php" })
        {
            Check(StalkerProvider.NormalizeBaseUrl(url) == "http://195.0.0.1", "raíz del portal para " + url);
        }

        Check(StalkerProvider.NormalizeBaseUrl("http://line.example.xyz/stalker_portal/c/") == "http://line.example.xyz", "raíz de un portal bajo /stalker_portal/");
        Check(StalkerProvider.NormalizeBaseUrl("http://host:8080/c/") == "http://host:8080", "un puerto no estándar se conserva");

        foreach (var mac in new[] { "00:1A:79:d2:38:2d", "00-1a-79-D2-38-2D", "001A79D2382D", " 00:1a:79:d2:38:2d " })
        {
            Check(StalkerProvider.NormalizeMac(mac) == "00:1A:79:D2:38:2D", "MAC normalizada para " + mac);
        }

        var rejected = 0;
        foreach (var bad in new[] { "00:1A:79:D2:38", "zz:1A:79:D2:38:2D:00", string.Empty })
        {
            try
            {
                StalkerProvider.NormalizeMac(bad);
            }
            catch (ArgumentException)
            {
                rejected++;
            }
        }

        Check(rejected == 3, "una MAC incompleta o inválida se rechaza");
        Check(StalkerProvider.ProviderId("AB12cd34") == "stb-ab12cd34", "el id de proveedor va en minúsculas (así lo devuelve ProviderUrl)");
        // Salud: un 200 sin video no es un canal vivo.
        var ts = new byte[188 * 4];
        for (var i = 0; i < ts.Length; i += 188) ts[i] = 0x47;
        Check(Jellyfin.Plugin.JellyTuner.Services.ChannelHealthCheckService.MediaProblem(ts) is null, "MPEG-TS cuenta como video");
        Check(Jellyfin.Plugin.JellyTuner.Services.ChannelHealthCheckService.MediaProblem("#EXTM3U\n#EXTINF:6,\na.ts\n"u8) is null, "lista HLS con segmentos cuenta como video");
        Check(Jellyfin.Plugin.JellyTuner.Services.ChannelHealthCheckService.MediaProblem("#EXTM3U\n#EXT-X-VERSION:3\n"u8) is not null, "lista HLS vacía no cuenta");
        Check(Jellyfin.Plugin.JellyTuner.Services.ChannelHealthCheckService.MediaProblem([]) is not null, "un 200 sin cuerpo no cuenta");
        Check(Jellyfin.Plugin.JellyTuner.Services.ChannelHealthCheckService.MediaProblem("<html><body>Channel offline</body></html>"u8) is not null, "una página no cuenta");
        Check(Jellyfin.Plugin.JellyTuner.Services.ChannelHealthCheckService.MediaProblem(ts.AsSpan(0, 200)) is not null, "un TS que se corta tras un paquete no cuenta");

        var logged =Jellyfin.Plugin.JellyTuner.PluginLog.Redact("http://h/play/live.php?mac=00:1A:79:AA:BB:CC&stream=1&extension=ts&play_token=SECRET1");
        Check(!logged.Contains("00:1A:79", StringComparison.Ordinal) && !logged.Contains("SECRET1", StringComparison.Ordinal) && logged.Contains("stream=1", StringComparison.Ordinal), "el log no muestra la MAC ni el play_token: " + logged);
        Console.WriteLine("PASS: portales MAC (dirección, MAC, id de proveedor y log sin credenciales).");
    }

    /// <summary>Chequeo en vivo contra un portal real (solo con <c>--stb &lt;portal&gt; &lt;mac&gt; [texto de categoría]</c>).</summary>
    /// <param name="url">Dirección del portal.</param>
    /// <param name="mac">MAC de la cuenta.</param>
    /// <param name="categoryText">Texto a buscar en las categorías.</param>
    /// <returns>Una tarea.</returns>
    internal static async Task LiveAsync(string url, string mac, string categoryText)
    {
        using var provider = new StalkerProvider(new Jellyfin.Plugin.JellyTuner.Models.StalkerPortal { Url = url, Mac = StalkerProvider.NormalizeMac(mac) });
        using var http = new HttpClient();
        var (expires, categories) = await provider.CheckAsync(CancellationToken.None);
        Console.WriteLine($"LIVE stb: cuenta OK, vence {expires}, {categories} categorías.");
        var all = await provider.ListCategoriesAsync(http, CancellationToken.None);
        var cat = all.FirstOrDefault(c => c.Title.Contains(categoryText, StringComparison.OrdinalIgnoreCase)) ?? all[0];
        var channels = await provider.ListCategoryAsync(cat.Id, http, CancellationToken.None);
        Console.WriteLine($"LIVE stb: categoría «{cat.Title}» → {channels.Count} canales; primero «{channels[0].Name}» (grupo {channels[0].Group}).");
        var stream = await provider.ResolveStreamAsync(channels[0].Id, http, CancellationToken.None);
        using var response = await http.GetAsync(stream.Url, HttpCompletionOption.ResponseHeadersRead);
        var head = new byte[188];
        var read = await (await response.Content.ReadAsStreamAsync()).ReadAsync(head);
        Console.WriteLine($"LIVE stb: create_link → {(int)response.StatusCode}, {(read > 0 && head[0] == 0x47 ? "MPEG-TS" : "no es TS")}.");
        var guide = await provider.GetProgrammesAsync(http, channels.Take(2).ToList(), 24, CancellationToken.None);
        Console.WriteLine($"LIVE stb: guía de 2 canales → {guide.Count} programas" + (guide.Count > 0 ? $", primero «{guide.OrderBy(static p => p.Start).First().Title}»." : "."));
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
