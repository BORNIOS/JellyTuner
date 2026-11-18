using System.Text.Json;
using Jellyfin.Plugin.JellyTV.Services.Storage;
using Jellyfin.Plugin.JellyTV.Services.Tmdb;

/// <summary>El resultado del enriquecimiento se guarda entre sincronizaciones: la siguiente no vuelve a preguntar a TMDB.</summary>
internal static class EnrichmentCacheRegression
{
    internal static void Run()
    {
        var meta = new TmdbMetadata
        {
            TmdbId = 603,
            MediaType = "movie",
            Overview = "Un hacker descubre la verdad.",
            PosterPath = "/p.jpg",
            BackdropPath = "/b.jpg",
            Genres = ["Acción"],
            Cast = [new EnrichCastMember { Name = "Keanu Reeves", Role = "actor" }],
            ExternalIds = new Dictionary<string, string?> { ["imdb"] = "tt0133093" },
        };
        var back = JsonSerializer.Deserialize<TmdbMetadata>(JsonSerializer.Serialize(meta))!;
        Check(back.IsMatch && back.TmdbId == 603 && back.PosterPath == "/p.jpg" && back.Cast.Single().Name == "Keanu Reeves" && back.ExternalIds["imdb"] == "tt0133093", "los metadatos vuelven intactos del JSON guardado");

        var folder = Path.Combine(Path.GetTempPath(), "jellytv-cache-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new JsonFileStore(folder);
            var now = DateTimeOffset.UtcNow;
            store.SaveEnrichmentCache([
                new EnrichmentCacheEntry("matrix|movie|1999|-", JsonSerializer.Serialize(meta), now.AddDays(30)),
                new EnrichmentCacheEntry("nada|-|-|-", null, now.AddDays(7)),
                new EnrichmentCacheEntry("viejo|-|-|-", null, now.AddMinutes(-1)),
            ]);
            var loaded = store.LoadEnrichmentCache();
            Check(loaded.Count == 2 && loaded.Any(e => e.Payload is null && e.Key == "nada|-|-|-"), "se cargan los vigentes (con y sin coincidencia) y no los caducados");

            store.SaveEnrichmentCache([new EnrichmentCacheEntry("nada|-|-|-", JsonSerializer.Serialize(meta), now.AddDays(30))]);
            Check(store.LoadEnrichmentCache().Single(e => e.Key == "nada|-|-|-").Payload is not null, "un título que ahora sí coincide reemplaza su \"sin coincidencia\"");

            store.ClearEnrichmentCache();
            Check(store.LoadEnrichmentCache().Count == 0, "sincronizar desde cero vacía el caché");
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, true);
            }
        }

        Console.WriteLine("PASS: caché de enriquecimiento entre sincronizaciones (JSON de metadatos, vigencia, reemplazo y limpieza).");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException("FAIL: " + message);
        }
    }
}
