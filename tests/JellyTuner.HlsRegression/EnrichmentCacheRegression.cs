using System.Text.Json;
using Jellyfin.Plugin.JellyTuner.Services.Storage;
using Jellyfin.Plugin.JellyTuner.Services.Tmdb;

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

        var folder = Path.Combine(Path.GetTempPath(), "jellytuner-cache-" + Guid.NewGuid().ToString("N"));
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
        CheckPluginSqlContract();
    }

    // El proveedor PostgreSQL rechaza en ejecución todo identificador calificado ("tabla.columna") salvo EXCLUDED.: un fallo
    // así solo aparecía en el log de producción. Se aplica la misma regla a cada literal SQL del almacén.
    private static void CheckPluginSqlContract()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Jellyfin.Plugin.JellyTuner", "Services", "Storage", "PostgresSchemaStore.cs")))
        {
            dir = dir.Parent;
        }

        if (dir is null)
        {
            Console.WriteLine("SKIP: contrato SQL (no se encontró el código fuente).");
            return;
        }

        var source = File.ReadAllText(Path.Combine(dir.FullName, "Jellyfin.Plugin.JellyTuner", "Services", "Storage", "PostgresSchemaStore.cs"));
        var qualified = new System.Text.RegularExpressions.Regex("(?:\\\"[A-Za-z_][A-Za-z0-9_]*\\\"|[A-Za-z_][A-Za-z0-9_]*)\\s*\\.");
        var excluded = new System.Text.RegularExpressions.Regex("\\bexcluded\\s*\\.", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var checkedCount = 0;
        foreach (System.Text.RegularExpressions.Match literal in System.Text.RegularExpressions.Regex.Matches(source, "\\$?\"((?:[^\"\\\\]|\\\\.)*)\""))
        {
            var sql = literal.Groups[1].Value;
            if (!System.Text.RegularExpressions.Regex.IsMatch(sql, "\\b(INSERT INTO|DELETE FROM|UPDATE SET|SELECT .* FROM)\\b"))
            {
                continue;
            }

            checkedCount++;
            Check(!qualified.IsMatch(excluded.Replace(sql, string.Empty)), "SQL con identificador calificado (el proveedor lo rechaza): " + sql);
        }

        Check(checkedCount > 10, "el contrato SQL revisó muy pocas sentencias (" + checkedCount + ")");
        Console.WriteLine($"PASS: contrato SQL del esquema privado ({checkedCount} sentencias sin identificadores calificados).");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException("FAIL: " + message);
        }
    }
}
