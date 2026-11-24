using System;
using System.Net;
using System.Net.Http;

namespace Jellyfin.Plugin.JellyTuner.Services;

/// <summary>
/// No proxy of the requested exit country answered: the failure is the proxy's, not the stream's.
/// </summary>
internal sealed class ExitUnavailableException : HttpRequestException
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ExitUnavailableException"/> class.
    /// </summary>
    /// <param name="message">What failed.</param>
    /// <param name="inner">Last proxy error, if any.</param>
    public ExitUnavailableException(string message, Exception? inner)
        : base(message, inner, HttpStatusCode.BadGateway)
    {
    }
}
