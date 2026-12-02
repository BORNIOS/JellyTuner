using System.Text.Json;
using System.Text.RegularExpressions;

/// <summary>La página de configuración se traduce con un diccionario español → inglés: nada puede quedarse sin traducción ni perder un marcador.</summary>
internal static class I18nRegression
{
    internal static void Run()
    {
        var page = ReadPage();

        var dictionary = ReadObject(page, "var JT_EN = ", "var JT_EN_HTML = ");
        var htmlDictionary = ReadObject(page, "var JT_EN_HTML = ", "var JT_LANG");
        Check(dictionary.Count > 300, "el diccionario inglés tiene las cadenas de la página");

        // Toda plantilla t('…') del código tiene traducción (si no, en inglés se vería español).
        var calls = Regex.Matches(page, @"(?<![A-Za-z0-9_.$])t\('((?:[^'\\]|\\.)*)'", RegexOptions.None, TimeSpan.FromSeconds(5))
            .Select(static m => Unescape(m.Groups[1].Value))
            .Distinct()
            .ToList();
        Check(calls.Count > 20, "se encontraron las llamadas t() de la página");
        var missing = calls.Where(c => !dictionary.ContainsKey(c)).ToList();
        Check(missing.Count == 0, "plantillas t() sin traducción al inglés: " + string.Join(" | ", missing.Take(5)));

        // Cada traducción conserva los mismos marcadores {0}, {1}…
        var placeholder = new Regex(@"\{\d+\}", RegexOptions.Compiled, TimeSpan.FromSeconds(1));
        var broken = dictionary.Where(kv => !placeholder.Matches(kv.Key).Select(static m => m.Value).OrderBy(static v => v, StringComparer.Ordinal)
            .SequenceEqual(placeholder.Matches(kv.Value).Select(static m => m.Value).OrderBy(static v => v, StringComparer.Ordinal))).Select(static kv => kv.Key).ToList();
        Check(broken.Count == 0, "traducciones que pierden o cambian un marcador: " + string.Join(" | ", broken.Take(5)));

        // Ninguna traducción puede estar vacía.
        Check(dictionary.All(static kv => !string.IsNullOrWhiteSpace(kv.Value)), "ninguna traducción está vacía");

        // Cada párrafo marcado con data-i18n tiene su HTML en inglés, con las mismas etiquetas.
        var ids = Regex.Matches(page[..page.IndexOf("<script", StringComparison.Ordinal)], @"data-i18n=""(m\d+)""", RegexOptions.None, TimeSpan.FromSeconds(1)).Select(static m => m.Groups[1].Value).ToList();
        Check(ids.Count >= 8 && ids.All(htmlDictionary.ContainsKey), "cada párrafo con formato tiene su traducción");

        // El texto de los proveedores del catálogo sale de un solo sitio y lleva la misma estructura.
        foreach (var provider in new[] { "pluto", "plex", "tubi", "runtime", "canela", "roku" })
        {
            Check(Regex.IsMatch(page, provider + @": \['[^']+', (null|'[^']+')\]", RegexOptions.None, TimeSpan.FromSeconds(1)), "nota del proveedor " + provider + " con el formato único");
        }

        Console.WriteLine($"PASS: i18n de la página ({dictionary.Count} cadenas, {calls.Count} plantillas t(), {ids.Count} párrafos con formato).");

        var serverMessages = CheckServerMessages(page, dictionary);
        Console.WriteLine($"PASS: i18n de los mensajes del servidor ({serverMessages} frases en español, todas con traducción o marcadas como internas).");
    }

    // Textos en español del código C# que nunca llegan al panel: datos que se comparan, de guía o de registro. Cada uno con su motivo.
    private static readonly (string File, string Text)[] InternalSpanish =
    [
        ("EpgClassifier.cs", string.Empty), // palabras clave con las que se reconoce el relleno de una guía
        (string.Empty, "Sin título"), // título de un programa en la guía XMLTV, no del panel
        ("RokuProvider.cs", "Canales mexicanos"), // nombre de una categoría de Roku que se descarta
        ("EnrichmentGate.cs", string.Empty), // motivos que solo van al registro
        ("PlaybackDiagnostics.cs", string.Empty), // registro de diagnóstico
        ("PlaybackInfoProfileCaptureFilter.cs", string.Empty), // registro de diagnóstico
        ("EpgFilterService.cs", "corroborados por otra fuente"), // continuación de una línea de registro
        ("EpgFilterService.cs", "ya completos:"), // continuación de una línea de registro
        ("EpgFilterService.cs", "[EPG] Enriquecimiento"), // continuación de una línea de registro
        ("GuideChannelCatalog.cs", "guía "), // origen de un candidato ("guía Plex"): el panel lo traduce con jtIdentitySource
        ("SourceSyncTask.cs", string.Empty), // nombre en español de la tarea, solo con Jellyfin en español
        ("ChannelHealthCheckTask.cs", string.Empty), // nombre en español de la tarea, solo con Jellyfin en español
    ];

    private static readonly Regex SpanishMarker = new(
        @"[áéíóúñ¿¡]|\b(de|del|la|las|el|los|un|una|con|sin|por|para|se|que|está|hay|ya|canal|canales|fuente|fuentes|guía|cuenta|proveedor|ningún|ninguna)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

    private static readonly Regex CSharpLiteral = new(@"(\$?)""((?:[^""\\]|\\.)*)""", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex Hole = new(@"\{[^{}]*\}", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    // Cada frase en español que el servidor puede mandar al panel tiene traducción: exacta en JT_EN o por una plantilla de JT_EN_RX
    // (con datos de ejemplo en los huecos). Una frase nueva sin traducción hace fallar esta prueba.
    private static int CheckServerMessages(string page, Dictionary<string, string> dictionary)
    {
        var patterns = ReadPatterns(page);
        var source = Path.GetFullPath(Path.Combine(PageFolder(), "..", ".."));
        var missing = new List<string>();
        var count = 0;
        foreach (var file in Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
                     .Where(static f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
        {
            var name = Path.GetFileName(file);
            var number = 0;
            foreach (var line in File.ReadLines(file))
            {
                number++;
                var trimmed = line.TrimStart();
                if (trimmed.StartsWith("//", StringComparison.Ordinal) || line.Contains("PluginLog.", StringComparison.Ordinal) || line.Contains("_logger.", StringComparison.Ordinal))
                {
                    continue;
                }

                foreach (Match literal in CSharpLiteral.Matches(line))
                {
                    var text = literal.Groups[2].Value;
                    if (!text.Contains(' ', StringComparison.Ordinal) || SpanishMarker.Matches(text).Count < (Regex.IsMatch(text, "[áéíóúñ¿¡]", RegexOptions.None, TimeSpan.FromSeconds(1)) ? 1 : 2)
                        || InternalSpanish.Any(i => (i.File.Length == 0 || name == i.File) && text.Contains(i.Text, StringComparison.Ordinal)))
                    {
                        continue;
                    }

                    count++;
                    // Los huecos de una cadena interpolada y lo que se concatena detrás reciben un dato de ejemplo.
                    var sample = literal.Groups[1].Value.Length > 0 ? Hole.Replace(text, "7") : text;
                    sample = Regex.Replace(sample, @"\{.*$", "7", RegexOptions.None, TimeSpan.FromSeconds(1));
                    if (sample.EndsWith(' '))
                    {
                        sample += "7";
                    }

                    if (Translate(sample.Trim(), dictionary, patterns) is null)
                    {
                        missing.Add($"{name}:{number}: {text}");
                    }
                }
            }
        }

        Check(count > 50, "se encontraron los mensajes en español del servidor");
        Check(missing.Count == 0, "mensajes del servidor sin traducción al inglés (añádelos a JT_EN o JT_EN_RX):\n  " + string.Join("\n  ", missing));

        // Un mensaje anidado sale entero en inglés, y lo que no es español (un nombre) se queda igual.
        Check(Translate("El portal no aceptó la cuenta: La MAC debe tener 12 dígitos hexadecimales (00:1A:79:…).", dictionary, patterns)
              == "The portal did not accept the account: The MAC must have 12 hexadecimal digits (00:1A:79:…).", "un error anidado se traduce completo");
        Check(Translate("Pluto TV no respondió: Proveedor desconocido: x", dictionary, patterns) == "Pluto TV did not respond: Unknown provider: x", "la plantilla traduce lo capturado y conserva los nombres");
        return count;
    }

    // Igual que jtLookup en i18n.js: frase exacta, o la primera plantilla que coincide entera, traduciendo a su vez lo capturado.
    private static string? Translate(string text, Dictionary<string, string> dictionary, List<(Regex Pattern, string English)> patterns)
    {
        if (dictionary.TryGetValue(text, out var exact))
        {
            return exact;
        }

        foreach (var (pattern, english) in patterns)
        {
            var match = pattern.Match(text);
            if (match.Success)
            {
                return Regex.Replace(english, @"\$(\d)", m =>
                {
                    var part = match.Groups[int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)].Value;
                    return part.Length > 0 && part != text && Translate(part, dictionary, patterns) is { } inner ? inner : part;
                }, RegexOptions.None, TimeSpan.FromSeconds(1));
            }
        }

        return null;
    }

    private static List<(Regex Pattern, string English)> ReadPatterns(string page)
    {
        const string Marker = "var JT_EN_RX = ";
        var start = page.IndexOf(Marker, StringComparison.Ordinal);
        Check(start >= 0, "se encontró JT_EN_RX");
        var end = page.IndexOf("];", start, StringComparison.Ordinal);
        var pairs = JsonSerializer.Deserialize<List<List<string>>>(page[(start + Marker.Length)..(end + 1)])!;
        Check(pairs.Count > 10 && pairs.All(static p => p.Count == 2), "JT_EN_RX es una lista de pares");
        return pairs.ConvertAll(static p => (new Regex("^" + p[0] + "$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)), p[1]));
    }

    private static Dictionary<string, string> ReadObject(string page, string startMarker, string endMarker)
    {
        var start = page.IndexOf(startMarker, StringComparison.Ordinal);
        var end = page.IndexOf(endMarker, start, StringComparison.Ordinal);
        Check(start >= 0 && end > start, "se encontró " + startMarker.Trim());
        var json = page[(start + startMarker.Length)..end].Trim().TrimEnd(';').Replace("<\\/", "</", StringComparison.Ordinal);
        return JsonSerializer.Deserialize<Dictionary<string, string>>(json)!;
    }

    // Literal de JavaScript → texto real (lo que ve el diccionario en ejecución).
    private static string Unescape(string literal)
        => Regex.Replace(
            literal.Replace("\\'", "'", StringComparison.Ordinal).Replace("\\\\", "\\", StringComparison.Ordinal),
            @"\\u([0-9A-Fa-f]{4})",
            static m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString(),
            RegexOptions.None,
            TimeSpan.FromSeconds(1));

    private static string PageFolder()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var folder = Path.Combine(dir.FullName, "Jellyfin.Plugin.JellyTuner", "Configuration", "Page");
            if (Directory.Exists(folder))
            {
                return folder;
            }
        }

        throw new FileNotFoundException("No se encontró Configuration/Page subiendo desde " + AppContext.BaseDirectory);
    }

    // La página se escribe en piezas (Configuration/Page); aquí se unen igual que en la compilación.
    private static string ReadPage()
    {
        {
            var folder = PageFolder();
            {
                var page = File.ReadAllText(Path.Combine(folder, "page.html"));
                foreach (var piece in new[] { "page.css", "i18n.js", "app.js" })
                {
                    var marker = new Regex("<!--@include " + Regex.Escape(piece) + @"-->\r?\n", RegexOptions.None, TimeSpan.FromSeconds(1));
                    Check(marker.IsMatch(page), "page.html incluye " + piece);
                    var text = File.ReadAllText(Path.Combine(folder, piece));
                    page = marker.Replace(page, _ => text);
                }

                return page;
            }
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
