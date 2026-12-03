using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.JellyTuner.Services.Providers;

/// <summary>
/// Un proveedor con un catálogo demasiado grande para listarlo entero (miles de canales): se recorre por categorías y solo se
/// piden los canales de la categoría que el administrador abre.
/// </summary>
internal interface ICategorizedProvider : IChannelProvider
{
    /// <summary>Lista las categorías del catálogo.</summary>
    /// <param name="client">Cliente por el que se consulta.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Las categorías.</returns>
    Task<IReadOnlyList<ProviderCategory>> ListCategoriesAsync(HttpClient client, CancellationToken cancellationToken);

    /// <summary>Lista los canales de una categoría.</summary>
    /// <param name="categoryId">Id de la categoría.</param>
    /// <param name="client">Cliente por el que se consulta.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Los canales de esa categoría.</returns>
    Task<IReadOnlyList<ProviderChannel>> ListCategoryAsync(string categoryId, HttpClient client, CancellationToken cancellationToken);
}

/// <summary>
/// Un proveedor cuyos canales se entregan como MPEG-TS continuo por el relay (portales MAC y Xtream Codes), no como lista HLS.
/// </summary>
internal interface IContinuousTsProvider : IChannelProvider
{
    /// <summary>Gets a value indicating whether cada reconexión necesita una dirección nueva (portal MAC: un <c>create_link</c> por conexión). Xtream usa una URL fija.</summary>
    bool ReopenPerConnection { get; }

    /// <summary>Cuenta a la reproducción de un canal mientras dure (para el latido del portal y el control de conexiones). Devuelve lo que hay que liberar al terminar.</summary>
    /// <returns>Un <see cref="System.IDisposable"/> que se libera al dejar de ver.</returns>
    System.IDisposable BeginViewing();
}

/// <summary>Una categoría del catálogo de un proveedor.</summary>
/// <param name="Id">Id en el proveedor.</param>
/// <param name="Title">Nombre que muestra el proveedor (suele llevar el país: "MX | Deportes", "┃DE┃ SKY SPORT").</param>
internal sealed record ProviderCategory(string Id, string Title);
