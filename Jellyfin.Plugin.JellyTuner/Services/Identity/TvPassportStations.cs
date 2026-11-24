using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.JellyTuner.Services.Identity;

/// <summary>
/// Finds the tvpassport.com station of a channel in the station directory of iptv-org: by the call sign of an over-the-air
/// station (<c>WSCV-DT.us</c> is "Telemundo (WSCV) Fort Lauderdale, FL") or by an exact name ("Univision - Pacific Feed").
/// </summary>
internal static class TvPassportStations
{
    private const string PageBase = "https://www.tvpassport.com/tv-listings/stations/";

    // Indicativo de EE. UU. (WSCV, KMEX) con su sufijo de señal digital opcional, en el tvg-id ("WSCV-DT.us") o en el nombre.
    // Tres letras solo con sufijo: "WWE" o "KTV" a secas son nombres, no indicativos.
    private static readonly Regex CallSign = new(@"^(?<cs>[KW][A-Z]{3}|[KW][A-Z]{2}(?=-))(?:-(?:DT|TV|CD|LD|LP|CA))?$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    // El indicativo de la estación entre paréntesis: "(WSCV)" o "(WSCV-DT)", no un subcanal como "(WSCV2)".
    private static readonly Regex StationCallSign = new(@"\((?<cs>[KW][A-Z]{2,3})(?:-(?:DT|TV|CD|LD|LP|CA))?\)", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>Address of a station page.</summary>
    /// <param name="siteId">Station id (<c>fox-deportes/1827</c>).</param>
    /// <returns>The page URL.</returns>
    internal static string Url(string siteId) => PageBase + siteId.Trim('/');

    /// <summary>
    /// The station of a channel, or null when there is none or more than one could be it.
    /// </summary>
    /// <param name="stations">Station directory.</param>
    /// <param name="name">Channel name.</param>
    /// <param name="tvgId">Channel guide id, if any.</param>
    /// <returns>The station id, or null.</returns>
    internal static string? Find(IReadOnlyList<GuideStation> stations, string name, string? tvgId)
    {
        var sign = CallSignOf(tvgId) ?? name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(CallSignOf).FirstOrDefault(static s => s is not null);
        if (sign is not null)
        {
            // Las versiones HD de una estación son la misma programación: vale la de nombre más corto.
            var bySign = stations
                .Where(st => StationCallSign.Match(st.Name) is { Success: true } m && m.Groups["cs"].Value == sign)
                .OrderBy(static st => st.Name.Length)
                .FirstOrDefault();
            if (bySign is not null)
            {
                return bySign.SiteId;
            }
        }

        // Nombre exacto (sin contar HD ni palabras de relleno). Las estaciones locales llevan indicativo y ciudad en el nombre,
        // así que solo coinciden así las señales nacionales.
        var wanted = NameMatcher.Normalize(name);
        if (wanted.Length == 0)
        {
            return null;
        }

        var byName = stations.Where(st => NameMatcher.Normalize(st.Name) == wanted).OrderBy(static st => st.Name.Length).ToList();
        return byName.Count > 0 ? byName[0].SiteId : null;
    }

    private static string? CallSignOf(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var dot = value.LastIndexOf('.');
        var match = CallSign.Match(dot > 0 ? value[..dot] : value);
        return match.Success ? match.Groups["cs"].Value : null;
    }
}
