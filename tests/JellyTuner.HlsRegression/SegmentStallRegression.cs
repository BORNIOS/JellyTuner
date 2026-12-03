using System.Diagnostics;
using System.Net;
using Jellyfin.Plugin.JellyTuner.Controllers;

/// <summary>
/// Producción (That's Rock, 2026-12-01): un segmento cuya descarga se colgaba a la mitad dejaba al reproductor sin video, sin reintento
/// ni registro. El relay ahora lee el segmento completo con un vigilante y lo da por perdido (para reintentar) si se detiene.
/// </summary>
internal static class SegmentStallRegression
{
    internal static async Task RunAsync()
    {
        var payload = Enumerable.Range(0, 300_000).Select(static i => (byte)i).ToArray();

        var ok = await JellyTunerController.ReadSegmentBodyAsync(Response(new MemoryStream(payload), payload.Length), CancellationToken.None);
        Check(ok is not null && ok.SequenceEqual(payload), "un segmento normal llega completo");

        var truncated = await JellyTunerController.ReadSegmentBodyAsync(Response(new MemoryStream(payload[..1000]), payload.Length), CancellationToken.None);
        Check(truncated is null, "un segmento con menos bytes de los anunciados se descarta para reintentar");

        var watch = Stopwatch.StartNew();
        var stalled = await JellyTunerController.ReadSegmentBodyAsync(Response(new StallingStream(payload[..50_000]), payload.Length), CancellationToken.None);
        watch.Stop();
        Check(stalled is null && watch.Elapsed < TimeSpan.FromSeconds(10), $"un origen que deja de mandar datos se detecta en segundos (tardó {watch.Elapsed.TotalSeconds:F1} s)");

        Console.WriteLine($"PASS: relay de segmentos con vigilante (completo, incompleto descartado, colgado detectado en {watch.Elapsed.TotalSeconds:F1} s).");
    }

    private static HttpResponseMessage Response(Stream body, long length)
    {
        var content = new StreamContent(body);
        content.Headers.ContentLength = length;
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    /// <summary>Entrega unos bytes y después no vuelve a responder (como una conexión colgada).</summary>
    private sealed class StallingStream(byte[] head) : Stream
    {
        private int _position;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => _position; set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_position < head.Length)
            {
                var n = Math.Min(buffer.Length, head.Length - _position);
                head.AsMemory(_position, n).CopyTo(buffer);
                _position += n;
                return n;
            }

            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
