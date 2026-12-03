using System;

namespace Jellyfin.Plugin.JellyTuner.Models;

/// <summary>
/// Una cuenta de un proveedor Xtream Codes: servidor, usuario y contraseña. Con eso se lista su catálogo por categorías y se importan
/// canales desde el Catálogo. La dirección de reproducción es fija (<c>/live/usuario/clave/{id}.ts</c>), sin token ni ventanas.
/// </summary>
public class XtreamAccount
{
    /// <summary>Gets or sets the short id (part of the provider id <c>xc-{Id}</c> stored in each imported channel).</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];

    /// <summary>Gets or sets the name shown in the Catálogo (the server host when left empty).</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the server base address (for example <c>http://host:8080</c>).</summary>
    public string Url { get; set; } = string.Empty;

    /// <summary>Gets or sets the account username.</summary>
    public string Username { get; set; } = string.Empty;

    /// <summary>Gets or sets the account password.</summary>
    public string Password { get; set; } = string.Empty;
}
