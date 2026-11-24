using System.Collections.Generic;

namespace Jellyfin.Plugin.JellyTuner.Services.Identity;

/// <summary>
/// What the plugin keeps of the iptv-org database: the channels and the tvpassport.com station directory.
/// </summary>
/// <param name="Channels">Channels.</param>
/// <param name="TvPassportStations">Every tvpassport.com station the database lists.</param>
internal sealed record IptvOrgSnapshot(List<IptvOrgChannel> Channels, List<GuideStation> TvPassportStations);
