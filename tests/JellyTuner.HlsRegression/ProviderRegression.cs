using System.Net;
using System.Net.Http;
using System.Xml.Linq;
using Jellyfin.Plugin.JellyTuner.Configuration;
using Jellyfin.Plugin.JellyTuner.Models;
using Jellyfin.Plugin.JellyTuner.Services.Providers;

/// <summary>Los proveedores FAST (Pluto, Plex, Tubi) se leen con respuestas reales guardadas; con --live se prueban contra la red.</summary>
internal static class ProviderRegression
{
    private static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "providers", name));

    internal static async Task RunAsync()
    {
        // ── Direcciones internas ──
        const string plexId = "608049aefa2b8ae93c2c3a63-67db3546d66f778a752f7eaa";
        var channelUrl = ProviderUrl.Channel("plex", plexId);
        Check(ProviderUrl.IsProviderUrl(channelUrl) && !ProviderUrl.IsProviderUrl("https://example.com/a.m3u8"), "solo jtv-provider:// es una dirección interna");
        Check(ProviderUrl.TryParseChannel(channelUrl, out var parsedProvider, out var parsedId) && parsedProvider == "plex" && parsedId == plexId, "la dirección de un canal se lee de vuelta");
        Check(ProviderUrl.TryParseGuide(ProviderUrl.Guide("tubi"), out var guideProvider) && guideProvider == "tubi" && !ProviderUrl.TryParseChannel(ProviderUrl.Guide("tubi"), out _, out _), "la dirección de la guía no se confunde con la de un canal");

        // ── Pluto ──
        var session = PlutoProvider.ParseBoot(Fixture("pluto-boot.json"));
        Check(session.Country == "MX" && session.StitcherServer.StartsWith("https://", StringComparison.Ordinal), "boot: país y servidor de streams");
        Check(PlutoProvider.JwtExpiry(session.Token) == DateTimeOffset.FromUnixTimeSeconds(1794558655), "la caducidad se lee del JWT");
        Check(PlutoProvider.JwtExpiry("no-es-un-jwt") is null, "un token que no es JWT no rompe nada");
        var plutoStream = PlutoProvider.StreamUrl(session, "5dcde437229eff00091b6c30");
        Check(plutoStream.Contains("/v2/stitch/hls/channel/5dcde437229eff00091b6c30/master.m3u8?", StringComparison.Ordinal) && plutoStream.Contains("&jwt=" + session.Token, StringComparison.Ordinal), "dirección de reproducción de Pluto con su JWT");
        var plutoChannels = PlutoProvider.ParseChannels(Fixture("pluto-channels.json"), Fixture("pluto-categories.json"), session.Country);
        Check(plutoChannels.Count == 2 && plutoChannels[0].Id == "5dcde437229eff00091b6c30" && plutoChannels[0].Number == 18, "canales de Pluto");
        Check(plutoChannels[0].Logo!.Contains("colorLogoPNG", StringComparison.Ordinal) && plutoChannels[0].Group is not null && plutoChannels[0].Country == "MX", "logo a color, categoría y país");
        var plutoProgrammes = PlutoProvider.ParseTimelines(Fixture("pluto-timelines.json"));
        Check(plutoProgrammes.Count == 2 && plutoProgrammes.All(p => p.ChannelId == "5dcb62e63d4d8f0009f36881" && p.Stop > p.Start && p.Title.Length > 0), "guía de Pluto");

        // ── Plex ──
        var plexChannels = PlexProvider.ParseChannels(Fixture("plex-channels.json"));
        Check(plexChannels.Count == 2 && plexChannels.All(c => c.Country == "MX"), "Plex: los canales ocultos se omiten y el país sale del título");
        var pelimex = plexChannels.Single(c => c.Name == "PeliMex");
        Check(pelimex.Id == plexId && pelimex.Logo!.EndsWith(".png", StringComparison.Ordinal), "PeliMex con el id largo de Plex y su logo");
        var grid = PlexProvider.ParseGrid(Fixture("plex-grid.json"), plexId);
        Check(grid.Count == 2 && grid.All(p => p.ChannelId == plexId && p.Stop > p.Start), "guía de Plex");
        Check(grid[1].Title == "Serie de prueba" && grid[1].SubTitle == "Episodio 1" && grid[0].SubTitle is null, "un episodio lleva la serie como título y su nombre como subtítulo");

        // ── Tubi ──
        var groups = TubiProvider.ParseLivePage(Fixture("tubi-live.html"));
        Check(groups.Count == 2 && groups.Values.Contains("Noticias") && groups.Values.Contains("Deportes"), "Tubi: los ids y categorías salen del JSON de la página (con undefined y new Date)");
        Check(ProviderGuideWriter.RepairDoubleEncoding("Otro Caso de ViolacioÌ\u0081n").Normalize(System.Text.NormalizationForm.FormC) == "Otro Caso de Violación"
            && ProviderGuideWriter.RepairDoubleEncoding("Pelé: acción en la ñ") == "Pelé: acción en la ñ"
            && ProviderGuideWriter.RepairDoubleEncoding("Ã\u0081lbum") == "Álbum",
            "texto de proveedor codificado dos veces en UTF-8 se repara y el texto normal no se toca");
        var newShape = TubiProvider.ParseLivePage("<script>window.__data = {\"epg\":{\"contentIdsByContainer\":[{\"container_slug\":\"favorite_linear_channels\",\"contents\":[],\"name\":\"Favorites\"},{\"name\":\"Noticias\",\"contents\":[\"400000122\",400000162]}]}};</script>");
        Check(newShape.Count == 2 && newShape["400000122"] == "Noticias" && newShape.ContainsKey("400000162"), "Tubi: la página nueva (lista de categorías en vez de objeto) también se lee");
        var tubiChannels = TubiProvider.ParseChannels(Fixture("tubi-programming.json"), groups);
        Check(tubiChannels.Count == 2 && tubiChannels.All(c => c.Logo is not null && c.Group is not null), "canales de Tubi");
        Check(TubiProvider.ParseProgrammes(Fixture("tubi-programming.json")).Count >= 2, "guía de Tubi");
        using (var client = new HttpClient(new StubHandler(Fixture("tubi-programming.json"))))
        {
            var stream = await new TubiProvider().ResolveStreamAsync(tubiChannels[0].Id, client, CancellationToken.None);
            Check(stream.Url.StartsWith("https://", StringComparison.Ordinal) && !stream.Url.Contains('?', StringComparison.Ordinal) && stream.Token is null, "Tubi: la dirección va sin el token (se abre y redirige a uno nuevo)");
        }

        // ── The Roku Channel ──
        var rokuChannels = RokuProvider.ParseChannels(Fixture("roku-epg.json"));
        Check(rokuChannels.Count == 3 && rokuChannels[0].Id == "0c6b16c237195c84a07deb2fe28669d6" && rokuChannels[0].Name == "AZTECA UNO -1 hora" && rokuChannels[0].Number == 121
              && rokuChannels[0].Logo?.Contains("epgDarkLogo", StringComparison.Ordinal) == true,
            "Roku: id de estación desde la dirección de su guía, nombre, número y logo oscuro");
        Check(rokuChannels[0].Group == "Noticias y opinión" && ProviderCategories.Map(rokuChannels[0].Group, rokuChannels[0].Name) == "News",
            "Roku: solo las categorías temáticas (sin «Canales mexicanos» ni «Entretenimiento») y se reducen a las de Jellyfin");
        var rokuGuide = RokuProvider.ParseProgrammes(Fixture("roku-schedule.json"), "fdafe5fb37675afe8d8fd2e25ce192e6");
        Check(rokuGuide.Count == 2 && rokuGuide[0].Start == DateTimeOffset.FromUnixTimeSeconds(1796169600) && rokuGuide[0].Description is not null && rokuGuide[0].Image is not null && rokuGuide[0].SubTitle is null
              && rokuGuide[1].Title == "La Rosa de Guadalupe" && rokuGuide[1].SubTitle == "Episodio 12",
            "Roku: guía con serie como título y episodio como subtítulo; un horario imposible se descarta");
        Check(RokuProvider.ParsePlayback(Fixture("roku-playback-clear.json"))?.StartsWith("https://osm.sr.roku.com/osm/v1/hls/master/", StringComparison.Ordinal) == true
              && RokuProvider.ParsePlayback(Fixture("roku-playback-drm.json")) is null,
            "Roku: un canal sin DRM entrega su lista maestra y uno con Widevine se rechaza");

        // ── Canela TV ──
        var canelaChannels = CanelaProvider.ParseChannels(Fixture("canela-epg.json"), "mx");
        Check(canelaChannels.Count == 2 && canelaChannels[0].Id == "3052A289-026D-43E2-A4E5-577140AAA872" && canelaChannels[0].Name == "Canela TV" && canelaChannels[0].Country == "MX"
              && canelaChannels[0].Logo == "https://image-resizer-cloud-cdn.cms.api.canela.tv/image/3052A289-026D-43E2-A4E5-577140AAA872/0-1x1.jpg?width=300",
            "Canela: canales de la guía con el nombre en español, logo por id y país de la región");
        var canelaGuide = CanelaProvider.ParseProgrammes(Fixture("canela-epg.json"));
        Check(canelaGuide.Count == 2 && canelaGuide[0].Title == "Resurrección: Dirilis Ertugrul" && canelaGuide[0].SubTitle == "Amenaza de una Madre" && canelaGuide[0].Description == "Descripción larga."
              && canelaGuide[1].Title == "Only English" && canelaGuide[1].Description == "Solo corta." && canelaGuide[1].ChannelId == "3052A289-026D-43E2-A4E5-577140AAA881",
            "Canela: programas con título, episodio y sinopsis; los que terminan antes de empezar se descartan");
        const string canelaMaster = "https://amg00658-amg00658c104-canelatv-international-7980.playouts.now.amagi.tv/playlist/amg00658-canelamediafast-accionmexicana-canelatvinternational/playlist.m3u8";
        Check(CanelaProvider.CleanContentUrl(canelaMaster + "?rights_holder_id=amg00658c104&user_id=&app_bundle=~app_bundle~&did=~did~&coppa=0") == canelaMaster + "?rights_holder_id=amg00658c104&user_id=&coppa=0"
              && CanelaProvider.CleanContentUrl(canelaMaster + "?did=~did~") == canelaMaster && CanelaProvider.CleanContentUrl(canelaMaster) == canelaMaster,
            "Canela: la lista maestra pierde los marcadores ~...~ que rellena la web y conserva el resto");
        var canelaSecret = System.Text.Encoding.ASCII.GetBytes("secreto-de-prueba");
        var canelaToken = CanelaProvider.DeviceToken("dev-1", canelaSecret, DateTimeOffset.FromUnixTimeSeconds(1_800_000_000)).Split('.');
        static byte[] FromBase64Url(string s) => Convert.FromBase64String(s.Replace('-', '+').Replace('_', '/') + new string('=', (4 - (s.Length % 4)) % 4));
        var canelaPayload = System.Text.Encoding.UTF8.GetString(FromBase64Url(canelaToken[1]));
        Check(canelaToken.Length == 3
              && canelaToken[2] == Convert.ToBase64String(System.Security.Cryptography.HMACSHA256.HashData(canelaSecret, System.Text.Encoding.ASCII.GetBytes(canelaToken[0] + "." + canelaToken[1]))).TrimEnd('=').Replace('+', '-').Replace('/', '_')
              && canelaPayload == "{\"deviceId\":\"dev-1\",\"aud\":\"playback-auth-service\",\"iat\":1800000000,\"exp\":1800000030}",
            "Canela: el token del dispositivo es un JWT HS256 de 30 s firmado con el secreto del registro");

        // ── Runtime ──
        var runtimeChannels = RuntimeProvider.ParseChannels(Fixture("runtime-search.json"));
        Check(runtimeChannels.Count == 2 && runtimeChannels[0].Id == "3270-3269" && runtimeChannels[0].Name == "Runtime Español", "Runtime: el id junta el del video (reproductor) y el del canal (guía)");
        var runtimeUrl = RuntimeProvider.ExtractPlaylistUrl(Fixture("runtime-player.js"));
        Check(runtimeUrl is not null && runtimeUrl.StartsWith("https://stream.ads.ottera.tv/playlist.m3u8?", StringComparison.Ordinal) && !runtimeUrl.Contains('\\', StringComparison.Ordinal), "Runtime: la dirección HLS sale del script del reproductor sin las barras escapadas");
        Check(RuntimeProvider.ExtractPlaylistUrl("sin dirección") is null, "Runtime: un canal que no se ofrece no inventa una dirección");
        var runtimeGuide = RuntimeProvider.ParseProgrammes(Fixture("runtime-segments.json"), "3270-3269");
        Check(runtimeGuide.Count == 2 && runtimeGuide.All(p => p.ChannelId == "3270-3269" && p.Stop > p.Start) && runtimeGuide[1].Description == "Descripción larga.", "Runtime: guía con la descripción larga si falta la corta");
        using (var client = new HttpClient(new StubHandler(Fixture("runtime-page.html"))))
        {
            // La página de prueba solo trae el token: la dirección sale de otro script, así que aquí se espera el error claro.
            string? message = null;
            try
            {
                await new RuntimeProvider().ResolveStreamAsync("3270-3269", client, CancellationToken.None);
            }
            catch (InvalidOperationException ex)
            {
                message = ex.Message;
            }

            Check(message is not null && message.Contains("no entregó", StringComparison.Ordinal), "Runtime: sin dirección en la respuesta, el error lo explica");
        }

        // ── Guía en XMLTV ──
        var guidePath = Path.Combine(Path.GetTempPath(), "jellytuner-provider-" + Guid.NewGuid().ToString("N") + ".xml");
        try
        {
            ProviderGuideWriter.Write(guidePath, plutoChannels, plutoProgrammes.Append(new ProviderProgramme("5dcde437229eff00091b6c30", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddHours(1), "Con\u0001control", null, "R&B <3", null, null)).ToList());
            var xml = XDocument.Load(guidePath).Root!;
            Check(xml.Elements("channel").Count() == 2 && xml.Elements("programme").Count() == 3, "XMLTV: canales y programas");
            Check(xml.Elements("channel").First().Attribute("id")!.Value == "5dcde437229eff00091b6c30", "el id del canal del XMLTV es el id del proveedor (el tvg-id)");
            Check(xml.Elements("programme").Any(p => p.Element("title")!.Value == "Concontrol" && p.Element("desc")!.Value == "R&B <3"), "XMLTV: caracteres de control fuera y texto escapado");
            Check(xml.Elements("programme").First().Attribute("start")!.Value.EndsWith(" +0000", StringComparison.Ordinal), "horas en UTC");
        }
        finally
        {
            File.Delete(guidePath);
        }

        // ── Importación ──
        var config = new PluginConfiguration();
        var pluto = new PlutoProvider();
        var result = ProviderCatalogService.Import(config, pluto, plutoChannels, ["5dcde437229eff00091b6c30", "no-existe"], "us");
        Check(result == (1, 0, 0, true), "se importa solo lo que está en el catálogo y se da de alta la guía");
        var imported = config.Channels.Single();
        Check(imported.Name == "Pluto TV Cine Estelar" && imported.Type == ChannelEntry.FastType && imported.TvgId == "5dcde437229eff00091b6c30" && imported.Country == "MX", "el canal importado lleva su nombre, tipo FAST, tvg-id y país");
        Check(imported.Sources.Count == 1 && imported.Sources[0].Url == ProviderUrl.Channel("pluto", "5dcde437229eff00091b6c30") && imported.Sources[0].ExitCountry == "US", "su única fuente es la dirección interna, con el país de salida normalizado");
        Check(config.EpgSources.Single().Url == ProviderUrl.Guide("pluto"), "la guía del proveedor queda como fuente EPG");
        var again = ProviderCatalogService.Import(config, pluto, plutoChannels, ["5dcde437229eff00091b6c30"], null);
        Check(again == (0, 1, 0, false) && config.Channels.Count == 1 && config.EpgSources.Count == 1, "importar dos veces no duplica ni el canal ni la guía");
        Check(ProviderCatalogService.CountImported(config, "pluto") == 1 && ProviderCatalogService.CountImported(config, "plex") == 0, "el conteo es por proveedor");

        // ── Categorías: las de cada proveedor se reducen a las de Jellyfin (más Music y General) ──
        Check(ProviderCategories.Map("Películas", "Pluto TV Cine Estelar") == "Movies" && ProviderCategories.Map("Noticias", "N+") == "News" && ProviderCategories.Map("Deportes", "Fox") == "Sports", "categorías de proveedor a Movies, News y Sports (con acentos)");
        Check(ProviderCategories.Map("Kids & Family", "Nick") == "Kids" && ProviderCategories.Map("Infantil", "x") == "Kids" && ProviderCategories.Map("Music", "x") == "Music" && ProviderCategories.Map("Drama", "x") == "Series", "Kids, Music y Series");
        Check(ProviderCategories.Map(null, "Runtime Crimen") == "Series" && ProviderCategories.Map(null, "AYM Sports TV") == "Sports" && ProviderCategories.Map("Variedad", "Canal X") == "General" && ProviderCategories.Map(null, null) == "General", "sin categoría se deduce del nombre y lo demás es General");
        Check(ProviderCategories.Map("Películas infantiles", "x") == "Kids", "un canal infantil de películas es Kids, no Movies");
        // ── Respaldo de un canal que ya existe ──
        var own = new ChannelEntry { Name = "Mi Canal", Type = ChannelEntry.DirectType, Url = "https://oficial.example/live.m3u8", IsEnabled = true };
        config.Channels.Add(own);
        var secondId = plutoChannels[1].Id;
        var backup = ProviderCatalogService.Import(config, pluto, plutoChannels, [secondId], "us", new Dictionary<string, string> { [secondId] = own.Id });
        Check(backup == (0, 0, 1, false) && config.Channels.Count == 2, "como respaldo no se crea un canal nuevo ni se toca la guía");
        Check(own.Sources.Count == 2 && own.Sources[0].Url == "https://oficial.example/live.m3u8" && own.Sources[1].Url == ProviderUrl.Channel("pluto", secondId), "la fuente oficial sigue primero y la del proveedor va de respaldo");
        Check(own.Sources[1].Type == ChannelEntry.FastType && own.Sources[1].ExitCountry == "US" && own.Sources[1].Label == "Pluto TV" && own.Type == ChannelEntry.DirectType, "el respaldo es FAST con su país de salida y el canal sigue siendo Direct");
        var repeated = ProviderCatalogService.Import(config, pluto, plutoChannels, [secondId], "us", new Dictionary<string, string> { [secondId] = own.Id });
        Check(repeated == (0, 1, 0, false) && own.Sources.Count == 2, "repetir el respaldo no duplica la fuente");
        var gone = ProviderCatalogService.Import(config, pluto, plutoChannels, ["5dcde437229eff00091b6c30"], null, new Dictionary<string, string> { ["5dcde437229eff00091b6c30"] = "ya-no-existe" });
        Check(gone.Existing == 1, "un canal ya importado no se vuelve a añadir aunque se pida como respaldo");

        // Un canal del catálogo conserva su id y su guía: iptv-org solo aporta el país; y un tvg-id guardado como dirección interna se repara.
        var fromCatalog = new ChannelEntry
        {
            Name = "Archivos Forenses",
            TvgId = "5efb8c19b2678b000780d032",
            LogoUrl = "https://images.pluto.tv/forenses.png",
            Sources = [new ChannelSource { Url = ProviderUrl.Channel("pluto", "5efb8c19b2678b000780d032"), Type = ChannelEntry.FastType }]
        };
        Jellyfin.Plugin.JellyTuner.Services.Identity.ChannelIdentityService.Apply(
            fromCatalog,
            new Jellyfin.Plugin.JellyTuner.Services.Identity.IdentityCandidate { Name = "Archivos Forenses", IptvOrgId = "ArchivosForenses.us", Country = "US", LogoUrl = "https://i.imgur.com/x.png" },
            overwriteLogo: true,
            confirmed: false);
        Check(fromCatalog.TvgId == "5efb8c19b2678b000780d032" && fromCatalog.Identity?.IptvOrgId is null && fromCatalog.Country == "US" && fromCatalog.LogoUrl == "https://images.pluto.tv/forenses.png",
            "la identidad de iptv-org no cambia el tvg-id ni el logo de un canal del catálogo y le da el país");
        var broken = new Jellyfin.Plugin.JellyTuner.Configuration.PluginConfiguration();
        broken.Channels.Add(new ChannelEntry { Name = "X", TvgId = ProviderUrl.Channel("pluto", "abc123"), Url = ProviderUrl.Channel("pluto", "abc123"), Type = ChannelEntry.FastType });
        Check(Jellyfin.Plugin.JellyTuner.Plugin.NormalizeChannels(broken, persist: false) && broken.Channels[0].TvgId == "abc123", "un tvg-id guardado como dirección interna vuelve a ser el id del proveedor");

        // Un canal de Plex dado de alta con la dirección directa (token fijo) pasa a la interna: entra en la guía del proveedor.
        var legacy = new PluginConfiguration();
        legacy.Channels.Add(new ChannelEntry
        {
            Name = "Kanal D Drama",
            TvgId = "KANALD.uy",
            Sources =
            [
                new ChannelSource { Url = "https://oficial.example/kanald.m3u8" },
                new ChannelSource { Url = $"https://epg.provider.plex.tv/library/parts/{plexId}/?X-Plex-Token=abc", Type = ChannelEntry.DirectType },
            ]
        });
        Check(Jellyfin.Plugin.JellyTuner.Plugin.NormalizeChannels(legacy, persist: false)
            && legacy.Channels[0].Sources[1].Url == channelUrl && legacy.Channels[0].Sources[1].Type == ChannelEntry.FastType
            && legacy.Channels[0].Sources[0].Url == "https://oficial.example/kanald.m3u8",
            "la dirección directa de Plex pasa a la interna y la oficial no se toca");
        Check(ProviderUrl.FromDirectUrl($"https://epg.provider.plex.tv/library/parts/{plexId}.m3u8?X-Plex-Token=t") == channelUrl && ProviderUrl.FromDirectUrl("https://example.com/library/parts/x") is null, "solo las direcciones de partes de Plex se convierten");

        // La guía del proveedor empareja por el id de la fuente aunque el tvg-id del canal sea el de otra guía.
        var targets = Jellyfin.Plugin.JellyTuner.Services.EpgFilterService.BuildTargets(legacy);
        var match = Jellyfin.Plugin.JellyTuner.Services.EpgChannelMatcher.Match(targets, [new Jellyfin.Plugin.JellyTuner.Services.EpgSourceChannel(plexId, ["Vive Kanal D Drama"], "MX")]);
        Check(match.TryGetValue(plexId, out var byProvider) && byProvider.Key == "KANALD.uy" && byProvider.Method == "proveedor", "la guía del proveedor llega al canal por el id de su fuente de respaldo");

        // GatoTV abre la página del día con el programa de las 23:30 de la noche anterior: el resto del día no se corre 24 h.
        var gatoDay = new DateTime(2026, 11, 18);
        var gato = Jellyfin.Plugin.JellyTuner.Services.HtmlGuideExtractor.Extract(Fixture("gatotv-day.html"), Jellyfin.Plugin.JellyTuner.Services.HtmlGuideRecipes.GatoTv, gatoDay);
        var mexico = TimeZoneInfo.FindSystemTimeZoneById("America/Mexico_City");
        Check(gato.Count >= 15, "GatoTV: se leen las filas de la página");
        Check(TimeZoneInfo.ConvertTime(gato[0].Start, mexico).DateTime == gatoDay.AddDays(-1).AddHours(23.5), "GatoTV: la primera fila (23:30) es de la noche anterior");
        Check(TimeZoneInfo.ConvertTime(gato[1].Start, mexico).DateTime == gatoDay.AddHours(0.5), "GatoTV: la segunda fila (00:30) es de este día, no del siguiente");
        Check(gato.All(p => TimeZoneInfo.ConvertTime(p.Start, mexico).DateTime < gatoDay.AddDays(1).AddHours(6)), "GatoTV: ningún programa se va al día siguiente completo");

        // tvpassport: la receta incluida lee la página y cada programa toma la fecha completa que trae, no la deduce.
        var tvp = Jellyfin.Plugin.JellyTuner.Services.HtmlGuideExtractor.Extract(Fixture("tvpassport-day.html"), Jellyfin.Plugin.JellyTuner.Services.HtmlGuideRecipes.TvPassport, gatoDay);
        var hermosillo = TimeZoneInfo.FindSystemTimeZoneById("America/Hermosillo");
        Check(tvp.Count >= 20 && tvp[0].Title == "Noticias Telemundo AHORA", "tvpassport: se leen los programas de la página");
        Check(TimeZoneInfo.ConvertTime(tvp[0].Start, hermosillo).DateTime == gatoDay.AddHours(6), "tvpassport: hora en la zona que muestra la página");
        Check(TimeZoneInfo.ConvertTime(tvp[^1].Start, hermosillo).DateTime == gatoDay.AddDays(1).AddHours(5), "tvpassport: el último programa (05:00 del día siguiente) conserva su fecha");
        Check(Jellyfin.Plugin.JellyTuner.Services.HtmlGuideRecipes.Find("https://www.tvpassport.com/tv-listings/stations/fox-deportes/1827", null)?.Host == "tvpassport.com", "tvpassport: receta incluida");

        // Directorio de estaciones de tvpassport: indicativo del tvg-id o nombre exacto; las locales no coinciden por la cadena.
        var directory = new List<Jellyfin.Plugin.JellyTuner.Services.Identity.GuideStation>
        {
            new("telemundo-wscv-fort-lauderdale-fl-hd/16260", "Telemundo (WSCV) Fort Lauderdale, FL HD"),
            new("telemundo-wscv-fort-lauderdale-fl/3363", "Telemundo (WSCV) Fort Lauderdale, FL"),
            new("telexitos-wscv2-fort-laurderdale-fl/16765", "TeleXitos (WSCV2) Fort Laurderdale, FL"),
            new("univision--pacific-feed-hd/8137", "Univision - Pacific Feed HD"),
            new("univision--pacific-feed/1306", "Univision - Pacific Feed"),
            new("univision-kmex-los-angeles-ca/1100", "Univision (KMEX) Los Angeles, CA"),
            new("wwe-network/1", "WWE Network (WWEN) Stamford, CT"),
        };
        Check(Jellyfin.Plugin.JellyTuner.Services.Identity.TvPassportStations.Find(directory, "Telemundo 51 Miami", "WSCV-DT.us") == "telemundo-wscv-fort-lauderdale-fl/3363", "tvpassport: estación por indicativo del tvg-id");
        Check(Jellyfin.Plugin.JellyTuner.Services.Identity.TvPassportStations.Find(directory, "Univision Pacific Feed", null) == "univision--pacific-feed/1306", "tvpassport: estación por nombre exacto");
        Check(Jellyfin.Plugin.JellyTuner.Services.Identity.TvPassportStations.Find(directory, "Univision", "Univision.us") is null, "tvpassport: 'Univision' no es una afiliada local");
        Check(Jellyfin.Plugin.JellyTuner.Services.Identity.TvPassportStations.Find(directory, "WWE", null) is null, "tvpassport: un nombre de tres letras no es indicativo");
        Check(Jellyfin.Plugin.JellyTuner.Services.Identity.TvPassportStations.Url("fox-deportes/1827") == "https://www.tvpassport.com/tv-listings/stations/fox-deportes/1827", "tvpassport: dirección de la estación");

        // Guía de TCC (Uruguay): sus canales salen con el id de iptv-org cuando la base lo conoce, y de los repetidos queda uno.
        using (var tccDoc = System.Text.Json.JsonDocument.Parse(Fixture("tcc-guide.json")))
        {
            var tccChannels = new Dictionary<string, ProviderChannel>();
            var tccProgrammes = new List<ProviderProgramme>();
            Jellyfin.Plugin.JellyTuner.Services.TccGuide.Parse(tccDoc.RootElement, new Dictionary<string, string> { ["266"] = "bitMeLatinAmerica.mx", ["296"] = "CGTNSpanish.cn" }, tccChannels, tccProgrammes);
            Check(tccChannels.ContainsKey("bitMeLatinAmerica.mx") && tccChannels["bitMeLatinAmerica.mx"].Name == "bitMe HD", "TCC: el canal sale con su id de iptv-org y sin la etiqueta [Live]");
            Check(tccChannels.Keys.Count(k => k.StartsWith("tcc-", StringComparison.Ordinal)) == 1 && tccChannels.ContainsKey("tcc-dsports"), "TCC: 'DSports HD' y 'Dsports HD' son un solo canal");
            Check(tccProgrammes.Count(p => p.ChannelId == "tcc-dsports") == 7, "TCC: los programas de los dos 'DSports' van al mismo canal");
            Check(!tccChannels.Values.Any(c => c.Name.Contains("Playboy", StringComparison.OrdinalIgnoreCase)), "TCC: los canales para adultos no entran");
            Check(tccProgrammes.Count(p => p.ChannelId == "bitMeLatinAmerica.mx") == 3 && tccProgrammes.All(p => p.Stop > p.Start && p.Title.Length > 0), "TCC: programas con título, inicio y fin");
            var targetsTcc = new List<Jellyfin.Plugin.JellyTuner.Services.EpgTarget> { new("bitMeLatinAmerica.mx", "bitMe Latin America", "bitMeLatinAmerica.mx", "MX"), new("DSports.us", "DSports", "DSports.us", "US") };
            var tccMatch = Jellyfin.Plugin.JellyTuner.Services.EpgChannelMatcher.Match(targetsTcc, tccChannels.Values.Select(c => new Jellyfin.Plugin.JellyTuner.Services.EpgSourceChannel(c.Id, [c.Name])).ToList());
            Check(tccMatch.TryGetValue("bitMeLatinAmerica.mx", out var bit) && bit.Method == "tvg-id" && tccMatch.TryGetValue("tcc-dsports", out var ds) && ds.Key == "DSports.us", "TCC: bitMe Latin America por id y DSports por nombre");
        }

        Console.WriteLine("PASS: proveedores FAST (Pluto, Plex, Tubi, Runtime, Canela, Roku) -> canales, guía XMLTV, direcciones internas e importación.");
    }

    /// <summary>Prueba cada proveedor contra su servicio real: catálogo, dirección de reproducción, lista HLS y guía.</summary>
    internal static async Task LiveCheckAsync()
    {
        using var client = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All });
        foreach (IChannelProvider provider in new IChannelProvider[] { new RokuProvider(), new CanelaProvider(), new PlutoProvider(), new PlexProvider(), new TubiProvider(), new RuntimeProvider() })
        {
            var channels = await provider.ListChannelsAsync(client, CancellationToken.None);
            Check(channels.Count > 0, provider.Name + ": el catálogo no puede venir vacío");
            var sample = channels.Take(3).ToList();
            var stream = await provider.ResolveStreamAsync(sample[0].Id, client, CancellationToken.None);
            var master = await client.GetStringAsync(stream.Url);
            Check(master.StartsWith("#EXTM3U", StringComparison.Ordinal), provider.Name + ": la dirección resuelta debe devolver una lista HLS");
            var programmes = await provider.GetProgrammesAsync(client, sample, 24, CancellationToken.None);
            Check(programmes.Count > 0, provider.Name + ": la guía no puede venir vacía");
            Console.WriteLine($"LIVE {provider.Name}: {channels.Count} canales ({channels[0].Country ?? "?"}), '{sample[0].Name}' reproduce, {programmes.Count} programas de {sample.Count} canales.");
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    /// <summary>Responde siempre lo mismo, para probar a un proveedor sin red.</summary>
    private sealed class StubHandler(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
    }
}
