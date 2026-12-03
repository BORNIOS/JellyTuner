using System;
using System.Collections.Generic;
using System.Linq;

namespace Jellyfin.Plugin.JellyTuner.Services.Tmdb;

internal interface ITmdbMetadataMapper
{
    TmdbMetadata Map(TmdbSearchResult search, TmdbDetailResponse? detail);
}
