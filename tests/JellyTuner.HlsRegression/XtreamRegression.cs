using Jellyfin.Plugin.JellyTuner.Models;
using Jellyfin.Plugin.JellyTuner.Services.Providers;

/// <summary>Xtream Codes: la raíz del servidor, las credenciales de un enlace, el id de proveedor y la URL de reproducción HLS.</summary>
internal static class XtreamRegression
{
    internal static void Run()
    {
        Check(XtreamProvider.NormalizeBaseUrl("http://host:8080") == "http://host:8080", "la raíz conserva el puerto");
        Check(XtreamProvider.NormalizeBaseUrl("http://host:8080/get.php?username=u&password=p&type=m3u_plus") == "http://host:8080", "la raíz ignora el path del enlace");
        Check(XtreamProvider.NormalizeBaseUrl("host:8080") == "http://host:8080", "se asume http si falta el esquema");

        XtreamProvider.TryExtractCredentials("http://host:8080/get.php?username=juan&password=secreto&type=m3u", out var u, out var p);
        Check(u == "juan" && p == "secreto", "usuario y contraseña salen del enlace get.php");
        XtreamProvider.TryExtractCredentials("http://host:8080", out var u2, out var p2);
        Check(u2 is null && p2 is null, "una URL sin query no trae credenciales");

        Check(XtreamProvider.ProviderId("AB12cd34") == "xc-ab12cd34", "el id de proveedor va en minúsculas");

        var provider = new XtreamProvider(new XtreamAccount { Url = "http://host:8080", Username = "ju an", Password = "p/s" });
        var stream = provider.ResolveStreamAsync("2157650", null!, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
        Check(stream.Url == "http://host:8080/live/ju%20an/p%2Fs/2157650.m3u8", "la URL de reproducción es /live/usuario/clave/id.m3u8 con el usuario y la clave escapados: " + stream.Url);
        Check((ICategorizedProvider)provider is not IContinuousTsProvider, "Xtream se sirve por el relay HLS (el .ts corta en cada ventana de token)");

        // El chequeo de salud no se lleva la última conexión libre (ni prueba con la cuenta llena, donde el 403 no dice nada del canal).
        Check(Jellyfin.Plugin.JellyTuner.Services.ChannelHealthCheckService.XtreamProbeAllowed(1, 3), "con 1/3 en uso se prueba: queda otra libre");
        Check(!Jellyfin.Plugin.JellyTuner.Services.ChannelHealthCheckService.XtreamProbeAllowed(2, 3), "con 2/3 en uso no se prueba: se llevaría la última");
        Check(!Jellyfin.Plugin.JellyTuner.Services.ChannelHealthCheckService.XtreamProbeAllowed(3, 3), "con la cuenta llena no se prueba");
        Check(Jellyfin.Plugin.JellyTuner.Services.ChannelHealthCheckService.XtreamProbeAllowed(5, 0), "sin máximo declarado se prueba como antes");

        Console.WriteLine("PASS: Xtream Codes (raíz, credenciales del enlace, id de proveedor, URL de reproducción HLS y conexiones libres del chequeo).");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
