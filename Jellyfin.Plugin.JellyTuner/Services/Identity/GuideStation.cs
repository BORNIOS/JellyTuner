namespace Jellyfin.Plugin.JellyTuner.Services.Identity;

/// <summary>
/// A station page of a guide website that the iptv-org database lists, linked to a channel or not.
/// </summary>
/// <param name="SiteId">Page id on the website (<c>telemundo-wscv-fort-lauderdale-fl/3363</c>).</param>
/// <param name="Name">Station name as the website shows it (<c>Telemundo (WSCV) Fort Lauderdale, FL</c>).</param>
internal sealed record GuideStation(string SiteId, string Name);
