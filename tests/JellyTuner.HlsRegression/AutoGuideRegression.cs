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
