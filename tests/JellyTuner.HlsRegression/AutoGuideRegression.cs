using Jellyfin.Plugin.JellyTuner.Services;

/// <summary>Names taken from the real public per-country XMLTV files: the automatic guide must pair them with the channels.</summary>
internal static class AutoGuideRegression
{
    internal static void Run()
    {
        // Dos fuentes reales, cada una con su estilo de nombres: la de iptv-epg.org ("MX - TUDN Mexico") y la de epgshare01.
        var iptvEpg = new List<EpgSourceChannel>
        {
            new("TUDNMexico.mx", ["MX - TUDN Mexico"], "MX"),
            new("LasEstrellas.mx", ["MX - Las Estrellas"], "MX"),
            new("FOXSports.mx", ["MX - FOX Sports"], "MX"),
            new("FOXSports2.mx", ["MX - FOX Sports 2"], "MX"),
            new("AztecaUno.mx", ["MX - Azteca Uno"], "MX"),
            new("ESPN.mx", ["MX - ESPN"], "MX"),
            new("ESPN2.mx", ["MX - ESPN 2"], "MX"),
        };
        var epgShare = new List<EpgSourceChannel>
        {
            new("Canal.TUDN.(México).mx", ["Canal TUDN (México)"], "MX"),
            new("Canal.Fox.Sports.(México).mx", ["Canal Fox Sports (México)"], "MX"),
            new("Canal.Fox.Sports.2.(México).mx", ["Canal Fox Sports 2 (México)"], "MX"),
            new("Canal.Azteca.Uno.mx", ["Canal Azteca Uno"], "MX"),
            new("ESPN.MX.mx", ["ESPN MX"], "MX"),
            new("ESPN.2.mx", ["ESPN 2"], "MX"),
        };
        var targets = new List<EpgTarget>
        {
            new("TUDN.mx", "TUDN", "TUDN.mx", "MX"),
            new("FoxSports.mx", "Fox Sports", "FoxSports.mx", "MX"),
            new("FoxSports2.mx", "Fox Sports 2", "FoxSports2.mx", "MX"),
            new("AztecaUno.mx", "Azteca Uno", "AztecaUno.mx", "MX"),
            new("LasEstrellas.mx", "Las Estrellas", "LasEstrellas.mx", "MX"),
            new("ESPN.mx", "ESPN", "ESPN.mx", "MX"),
            new("ESPN2.mx", "ESPN 2", "ESPN2.mx", "MX"),
        };
        foreach (var (label, source) in new[] { ("iptv-epg.org", iptvEpg), ("epgshare01", epgShare) })
        {
            var match = EpgChannelMatcher.Match(targets, source);
            if (match.Values.Select(static m => m.Key).Distinct().Count() != match.Count)
            {
                throw new InvalidOperationException("two guide channels claimed the same channel in " + label);
            }

            foreach (var key in source == iptvEpg ? targets.Select(static t => t.Key) : targets.Select(static t => t.Key).Where(static k => k != "LasEstrellas.mx"))
            {
                if (!match.Values.Any(m => m.Key == key))
                {
                    throw new InvalidOperationException($"automatic guide ({label}) did not pair {key}");
                }

                Console.WriteLine($"PASS automatic guide ({label}) pairs {key}");
            }
        }

        // El prefijo de un país que no es ruido ("CO - ") ya no deja el nombre bajo el umbral (antes 0.85 frente a 0.9).
        var colombia = EpgChannelMatcher.Match(
            [new EpgTarget("WinPlusFutbol.co", "Win Sports +", "WinPlusFutbol.co", "CO")],
            [new EpgSourceChannel("WinSports+.co", ["CO - Win Sports+"], "CO"), new EpgSourceChannel("WinSports.co", ["CO - Win Sports"], "CO")]);
        if (!colombia.TryGetValue("WinSports+.co", out var plus) || plus.Key != "WinPlusFutbol.co" || colombia.ContainsKey("WinSports.co"))
        {
            throw new InvalidOperationException("automatic guide (iptv-epg.org) did not pair Win Sports + through the CO - prefix");
        }

        Console.WriteLine("PASS automatic guide (iptv-epg.org) pairs Win Sports + despite the country prefix");

        // El prefijo también dice el país: "AT - Cartoonito" (alemán) no es el Cartoonito de México.
        var austria = EpgChannelMatcher.Match([new EpgTarget("jtv:x", "Cartoonito", null, "MX")], [new EpgSourceChannel("Cartoonito.at", ["AT - Cartoonito"])]);
        if (austria.Count != 0)
        {
            throw new InvalidOperationException("automatic guide paired a Mexican channel with the Austrian feed");
        }

        // Una guía fiable que cubre un día manda sobre una por nombre que cubre más días.
        var now = DateTimeOffset.UtcNow;
        List<GuideItem> Hours(int count) => Enumerable.Range(0, count).Select(h => new GuideItem(now.AddHours(h), now.AddHours(h + 1), $"<programme><title>P{h}</title></programme>", true)).ToList();
        var merge = EpgMerger.Merge([new GuideCandidate("byname", "Otra", "nombre", false, Hours(160)), new GuideCandidate("byid", "Propia", "tvg-id", false, Hours(30))], now);
        if (merge.Primary?.SourceId != "byid" || merge.Contributed["byname"] == 0)
        {
            throw new InvalidOperationException("a name-matched guide became primary over a reliable one");
        }

        Console.WriteLine("PASS automatic guide: country prefix blocks foreign feeds and a name match only fills gaps");

        // iptv-epg.org publica 72 h de "No Data" para los canales sin datos: no le gana a una guía propia de 12 h ni rellena tras ella.
        var noData = Enumerable.Range(0, 72).Select(h => new GuideItem(now.AddHours(h), now.AddHours(h + 1), "<programme><title>No Data</title></programme>", false, IsPlaceholder: true)).ToList();
        var withOwn = EpgMerger.Merge([new GuideCandidate("auto-mx", "Automática", "tvg-id", false, noData), new GuideCandidate("own", "Guía propia", "propia", true, Hours(12))], now);
        if (withOwn.Primary?.SourceId != "own" || withOwn.Items.Count != 12)
        {
            throw new InvalidOperationException("placeholder programmes beat or padded a real guide");
        }

        var onlyNoData = EpgMerger.Merge([new GuideCandidate("auto-mx", "Automática", "tvg-id", false, noData)], now);
        if (onlyNoData.Items.Count != 72)
        {
            throw new InvalidOperationException("a channel with only placeholders lost them");
        }

        Console.WriteLine("PASS automatic guide: \"No Data\" placeholders never beat or pad real programmes");

        // Samsung TV Plus antepone el país a sus ids; un id de guía cualquiera no se toma por país.
        foreach (var (id, expected) in new[] { ("IT900003FU", "IT"), ("USBA300040WR", "US"), ("ATBD3700001EH", "AT"), ("US2200005Y2", "US"), ("ESPN2", null), ("FOXSPORTS2", null), ("ESPN.mx", "MX"), ("5efb8c19b2678b000780d032", null) })
        {
            if (EpgChannelMatcher.GuideCountryFromId(id) != expected)
            {
                throw new InvalidOperationException($"country of guide id {id} should be {expected ?? "none"}");
            }
        }

        // Ese país describe la guía, no al canal: un canal con el id de Samsung India (That's Rock) no se vuelve de la India.
        if (EpgChannelMatcher.CountryFromId("IN800003JE") is not null || EpgChannelMatcher.CountryFromId("ESPN.mx") != "MX")
        {
            throw new InvalidOperationException("a Samsung guide id must not give its country to the user's channel");
        }

        // Con país (propio o de su identidad), HGTV de EE. UU. no toma la guía de HGTV Italia.
        var samsung = new List<EpgSourceChannel> { new("IT900003FU", ["HGTV"], EpgChannelMatcher.GuideCountryFromId("IT900003FU")), new("US1000012AB", ["HGTV"], EpgChannelMatcher.GuideCountryFromId("US1000012AB")) };
        var hgtv = EpgChannelMatcher.Match([new EpgTarget("jtv:hgtv", "HGTV", null, "US")], samsung);
        if (hgtv.ContainsKey("IT900003FU") || !hgtv.ContainsKey("US1000012AB"))
        {
            throw new InvalidOperationException("a US channel took the Italian Samsung guide");
        }

        // Todas por nombre: manda el orden de las fuentes, no la que trae más horas; el relleno sigue al final.
        var nameOnly = EpgMerger.Merge([new GuideCandidate("noData", "Relleno", "nombre", false, noData), new GuideCandidate("first", "Configurada", "nombre", false, Hours(24)), new GuideCandidate("foreign", "Otro país", "nombre", false, Hours(160))], now);
        if (nameOnly.Primary?.SourceId != "first")
        {
            throw new InvalidOperationException("among name-only guides the one with more hours beat the higher-priority source");
        }

        // Reconocimiento automático por guía local: nombre exacto y único (Naturaleza Salvaje de Plex) sí; HGTV en dos países sin país conocido, no.
        var guides = new List<GuideChannelEntry>
        {
            new("Plex", "608049aefa2b8ae93c2c3a63", ["Naturaleza Salvaje"], "https://plex.example/n.png"),
            new("Plex", "6080ffff", ["Naturaleza Salvaje Kids"], null),
            new("Samsung", "IT900003FU", ["HGTV"], null),
            new("Samsung", "US1000012AB", ["HGTV"], null),
        };
        var nature = Jellyfin.Plugin.JellyTuner.Services.Identity.ChannelIdentityService.UniqueExactGuideMatch(guides, "Naturaleza Salvaje", null);
        var channel = new Jellyfin.Plugin.JellyTuner.Models.ChannelEntry { Name = "Naturaleza Salvaje" };
        if (nature is null)
        {
            throw new InvalidOperationException("Naturaleza Salvaje was not recognised from the Plex guide");
        }

        Jellyfin.Plugin.JellyTuner.Services.Identity.ChannelIdentityService.Apply(channel, nature, overwriteLogo: false, confirmed: false);
        if (channel.TvgId != "608049aefa2b8ae93c2c3a63" || channel.LogoUrl != "https://plex.example/n.png")
        {
            throw new InvalidOperationException("the Plex identity did not give the channel its guide id and logo");
        }

        if (Jellyfin.Plugin.JellyTuner.Services.Identity.ChannelIdentityService.UniqueExactGuideMatch(guides, "HGTV", null) is not null
            || Jellyfin.Plugin.JellyTuner.Services.Identity.ChannelIdentityService.UniqueExactGuideMatch(guides, "HGTV", "US")?.TvgId != "US1000012AB")
        {
            throw new InvalidOperationException("HGTV: two countries without a known country must stay unassigned, with US it is the US feed");
        }

        // Identidad confirmada a mano sin tvg-id: no se toca la identidad, pero toma el id de guía exacto y único de su país.
        var samsungGuides = new List<GuideChannelEntry> { new("Samsung", "US2200005Y2", ["Canal ViX"], "https://samsung.example/vix.png"), new("Samsung", "IT900003FU", ["HGTV"], null) };
        var vix = new Jellyfin.Plugin.JellyTuner.Models.ChannelEntry { Name = "ViX", Identity = new Jellyfin.Plugin.JellyTuner.Models.ChannelIdentity { Name = "ViX", Country = "US", Confirmed = true } };
        var confirmedHgtv = new Jellyfin.Plugin.JellyTuner.Models.ChannelEntry { Name = "HGTV", Identity = new Jellyfin.Plugin.JellyTuner.Models.ChannelIdentity { Name = "HGTV", Confirmed = true } };
        if (!Jellyfin.Plugin.JellyTuner.Services.Identity.ChannelIdentityService.FillConfirmedGuideId(vix, samsungGuides) || vix.TvgId != "US2200005Y2" || vix.Identity.Name != "ViX"
            || Jellyfin.Plugin.JellyTuner.Services.Identity.ChannelIdentityService.FillConfirmedGuideId(confirmedHgtv, samsungGuides) || confirmedHgtv.TvgId is not null)
        {
            throw new InvalidOperationException("a confirmed channel must take its own country's exact guide id and never another country's");
        }

        Console.WriteLine("PASS identity: Samsung ids carry their country, name-only guides follow source order, exact unique local-guide names are recognised");
    }
}

/// <summary>Opt-in check (<c>--live</c>) against the real public services; kept out of the default run because it needs the network.</summary>
internal static class AutoGuideLiveCheck
{
    internal static async Task RunAsync()
    {
        var http = new SimpleFactory();
        using var catalog = new Jellyfin.Plugin.JellyTuner.Services.Identity.IptvOrgCatalog(http, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        var tudn = await catalog.GetByIdAsync("TUDN.mx", CancellationToken.None);
        Console.WriteLine($"LIVE iptv-org TUDN.mx -> {tudn?.Name} | {tudn?.Country} | gatotv={tudn?.GatoTv} | logo={tudn?.Logo}");
        var found = await catalog.FindAsync("Fox Deportes", null, CancellationToken.None);
        Console.WriteLine("LIVE iptv-org 'Fox Deportes' -> " + string.Join(", ", found.Where(c => c.Name.Contains("Deportes", StringComparison.OrdinalIgnoreCase)).Select(c => c.Id)));
        var urls = await new AutoGuideCatalog(http).UrlsForAsync(["MX", "GB", "US"], CancellationToken.None);
        Console.WriteLine("LIVE auto guide files -> " + string.Join(", ", urls.Select(u => u[(u.LastIndexOf('/') + 1)..])));
    }

    private sealed class SimpleFactory : System.Net.Http.IHttpClientFactory
    {
        public System.Net.Http.HttpClient CreateClient(string name) => new() { Timeout = TimeSpan.FromMinutes(3) };
    }
}
