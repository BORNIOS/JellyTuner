using System;

namespace Jellyfin.Plugin.JellyTuner.Models;

/// <summary>
/// Cuenta de un portal MAC (Stalker/Ministra, el que usan los decodificadores MAG y STBEmu). El portal identifica al aparato
/// por su MAC: con la URL y la MAC basta para listar sus canales e importarlos desde el Catálogo.
/// </summary>
public class StalkerPortal
{
    /// <summary>Gets or sets the short id (part of the provider id <c>stb-{Id}</c> stored in each imported channel).</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];

    /// <summary>Gets or sets the name shown in the Catálogo (the portal host when left empty).</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the portal address as the provider gives it (for example <c>http://host:80/c/</c>).</summary>
    public string Url { get; set; } = string.Empty;

    /// <summary>Gets or sets the MAC address the portal knows the device by (00:1A:79:…).</summary>
    public string Mac { get; set; } = string.Empty;
}
