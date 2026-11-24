using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.JellyTuner.Services.Tmdb;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.JellyTuner.Services;

internal sealed class TmdbEnrichmentRunContext
{
    internal TmdbEnrichmentRunContext(
        string tmdbApiKey,
        HttpClient httpClient,
        int maxConcurrency,
        TimeSpan noMatchTtl,
        ILogger logger)
    {
        TmdbApiKey = tmdbApiKey;
        MaxConcurrency = maxConcurrency;
        NoMatchTtl = noMatchTtl;
        // TMDB ya no aplica el límite de 40 cada 10 s (hoy ~50 por segundo por IP); a 4/s el enriquecimiento diario tardaba 66 min.
        RateLimiter = new SlidingWindowTmdbRateLimiter(maxRequests: 40, window: TimeSpan.FromSeconds(2));
        TmdbClient = new TmdbClient(httpClient, RateLimiter, logger);
    }

    internal ConcurrentDictionary<string, TmdbMetadata> MemoryCache { get; }
        = new(StringComparer.Ordinal);

    internal SlidingWindowTmdbRateLimiter RateLimiter { get; }

    internal ITmdbClient TmdbClient { get; }

    internal int MaxConcurrency { get; }

    internal TimeSpan NoMatchTtl { get; }

    internal string TmdbApiKey { get; }
}
