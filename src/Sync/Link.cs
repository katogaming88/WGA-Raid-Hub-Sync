using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Sync;

/// <summary>What the site's link page sent back: a one-time code, or the officer pressing Cancel (Code null).</summary>
internal readonly record struct LinkAnswer(string? Code);

/// <summary>
/// The linking handshake with the site's /sync/link page (WGA-Raid-Hub #1452): a secret only this PC knows,
/// its hash sent to the site, and a one-time code coming back to a port on this PC.
/// </summary>
internal static class Link
{
    /// <summary>A fresh secret, 43 URL-safe characters. Never leaves this PC until the code is swapped for a key.</summary>
    public static string NewVerifier() => B64Url(RandomNumberGenerator.GetBytes(32));

    /// <summary>The site checks this against the secret when the code is swapped (PKCE, S256).</summary>
    public static string Challenge(string verifier) => B64Url(SHA256.HashData(Encoding.UTF8.GetBytes(verifier)));

    private static string B64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>The page the browser opens. The site refuses a device name over 64 characters or a system over 32.</summary>
    public static string PageUrl(string site, string device, string system, string challenge, int port) =>
        $"{site.TrimEnd('/')}/sync/link?device={Uri.EscapeDataString(Clip(device, 64))}" +
        $"&system={Uri.EscapeDataString(Clip(system, 32))}&challenge={challenge}&port={port}";

    private static string Clip(string text, int max) => text.Length <= max ? text : text[..max];

    /// <summary>
    /// Reads the browser's request line ("GET /callback?code=abc HTTP/1.1"). Null for anything that isn't the
    /// link page's answer (the browser asking for a favicon, a stranger poking the port).
    /// </summary>
    public static LinkAnswer? ParseRequestLine(string line)
    {
        var parts = line.Split(' ');
        if (parts.Length != 3 || parts[0] != "GET") return null;
        if (!Uri.TryCreate("http://127.0.0.1" + parts[1], UriKind.Absolute, out var uri) || uri.AbsolutePath != "/callback") return null;
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
        if (query["error"] == "cancelled") return new LinkAnswer(null);
        var code = query["code"];
        return string.IsNullOrEmpty(code) || code.Length > 200 ? null : new LinkAnswer(code);
    }
}

/// <summary>
/// Listens on 127.0.0.1 only, on a port Windows picks, until the link page answers. A bare TCP listener:
/// HttpListener needs an administrator's URL reservation, and this must work for any officer.
/// </summary>
internal sealed class LoopbackCatcher : IDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    public int Port { get; }

    public LoopbackCatcher()
    {
        listener.Start();
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    /// <summary>The page's answer. Throws OperationCanceledException when <paramref name="ct"/> fires first.</summary>
    public async Task<LinkAnswer> WaitAsync(CancellationToken ct)
    {
        while (true)
        {
            using var client = await listener.AcceptTcpClientAsync(ct);
            try
            {
                using var read = CancellationTokenSource.CreateLinkedTokenSource(ct);
                read.CancelAfter(TimeSpan.FromSeconds(5)); // A connection that says nothing can't hold the wait.
                var answer = Link.ParseRequestLine(await ReadLineAsync(client, read.Token));
                // The answer counts even if the browser has already gone and the reply can't be sent.
                try { await Reply(client, answer, ct); }
                catch (Exception e) when (e is IOException or SocketException) { }
                if (answer is { } done) return done;
            }
            catch (Exception e) when (e is IOException or SocketException or OperationCanceledException)
            {
                // Cancelled: stop waiting. Anything else is a dropped or silent connection: keep waiting.
                ct.ThrowIfCancellationRequested();
            }
        }
    }

    private static async Task<string> ReadLineAsync(TcpClient client, CancellationToken ct)
    {
        var stream = client.GetStream();
        var buffer = new byte[8192];
        var length = 0;
        while (length < buffer.Length)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(length), ct);
            if (n == 0) break;
            length += n;
            var end = Array.IndexOf(buffer, (byte)'\n', 0, length);
            if (end >= 0) return Encoding.ASCII.GetString(buffer, 0, end).TrimEnd('\r');
        }
        return "";
    }

    private static async Task Reply(TcpClient client, LinkAnswer? answer, CancellationToken ct)
    {
        var (status, text) = answer switch
        {
            // Not "Linked": Sync still has to swap the code, and that can fail.
            { Code: not null } => ("200 OK", "You can close this tab and go back to Sync."),
            { } => ("200 OK", "Link cancelled. You can close this tab."),
            _ => ("404 Not Found", "Not found."),
        };
        var body = $"<!doctype html><meta charset=utf-8><title>WGA Raid Hub Sync</title><p style=\"font:16px Segoe UI,sans-serif\">{text}</p>";
        var head = $"HTTP/1.1 {status}\r\nContent-Type: text/html; charset=utf-8\r\nCache-Control: no-store\r\n" +
                   $"Content-Length: {Encoding.UTF8.GetByteCount(body)}\r\nConnection: close\r\n\r\n";
        await client.GetStream().WriteAsync(Encoding.UTF8.GetBytes(head + body), ct);
    }

    public void Dispose() => listener.Stop();
}
