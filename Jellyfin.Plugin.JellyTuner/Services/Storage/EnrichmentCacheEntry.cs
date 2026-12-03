using System;

namespace Jellyfin.Plugin.JellyTuner.Services.Storage;

/// <summary>
/// Result of enriching one guide title, kept between syncs so the next sync does not ask TMDB again.
/// </summary>
/// <param name="Key">Normalized title key (title, expected type, year and country).</param>
/// <param name="Payload">Metadata as JSON, or <c>null</c> when no reliable match was found.</param>
/// <param name="ExpiresAt">When the entry must be looked up again.</param>
public sealed record EnrichmentCacheEntry(string Key, string? Payload, DateTimeOffset ExpiresAt);
