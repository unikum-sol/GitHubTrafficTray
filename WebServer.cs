using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace GitHubTrafficTray;

/// <summary>
/// Kleiner HTTP-Server für das lokale Netzwerk.
/// Liefert die Übersicht als Webseite (/) und alle Daten als JSON (/api/data, GET/HEAD).
/// Einzige Aktion: POST /api/fetch startet einen Abruf (Sperrzeit und Prüfung im Tray-Programm).
/// Die Daten werden vom UI-Thread als fertige JSON-Bytes übergeben, damit der Server
/// nie gleichzeitig mit einem Abruf auf die Datenobjekte zugreift.
/// </summary>
internal sealed class WebServer : IDisposable
{
    private const int MaxRequestHeaderBytes = 8192;

    /// <summary>
    /// Pflicht-Header für POST /api/fetch. Ein eigener Header zwingt Browser bei fremden Webseiten
    /// zu einer CORS-Vorabanfrage, die dieser Server nicht erlaubt. So kann nur die eigene Seite den Abruf auslösen.
    /// </summary>
    public const string FetchHeaderName = "X-GitHubTrafficTray";

    public sealed record FetchResponse(int StatusCode, string Message, int? RetryAfterSeconds = null);

    /// <summary>Wird bei POST /api/fetch aufgerufen. Muss selbst auf den UI-Thread wechseln.</summary>
    public Func<Task<FetchResponse>>? FetchRequested { get; set; }
    private const int MaxConcurrentClients = 16;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    private readonly SemaphoreSlim _clientSlots = new(MaxConcurrentClients, MaxConcurrentClients);
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private volatile byte[] _storeJson = Encoding.UTF8.GetBytes("{}");
    private volatile byte[] _statusJson = Encoding.UTF8.GetBytes("{}");

    public bool IsRunning => _listener is not null;
    public int Port { get; private set; }

    public void SetStoreJson(byte[] json) => _storeJson = json;
    public void SetStatusJson(byte[] json) => _statusJson = json;

    /// <summary>Startet den Server. Wirft eine Ausnahme, wenn der Port nicht geöffnet werden kann.</summary>
    public void Start(int port)
    {
        if (IsRunning) Stop();

        TcpListener listener;
        if (Socket.OSSupportsIPv6)
        {
            // Ein Socket für IPv4 und IPv6
            listener = new TcpListener(IPAddress.IPv6Any, port);
            listener.Server.DualMode = true;
        }
        else
        {
            listener = new TcpListener(IPAddress.Any, port);
        }
        // Verhindert, dass ein anderes Programm denselben Port zusätzlich belegt
        listener.ExclusiveAddressUse = true;

        try
        {
            listener.Start();
        }
        catch
        {
            listener.Server.Dispose();
            throw;
        }

        _listener = listener;
        _cts = new CancellationTokenSource();
        Port = port;
        _ = AcceptLoopAsync(listener, _cts.Token);
    }

    public void Stop()
    {
        var listener = _listener;
        var cts = _cts;
        _listener = null;
        _cts = null;
        if (listener is null) return;

        try { cts?.Cancel(); } catch { /* bereits beendet */ }
        try { listener.Stop(); } catch { /* bereits geschlossen */ }
        cts?.Dispose();
    }

    public void Dispose() => Stop();

    /// <summary>Verständliche Meldung, wenn der Port nicht geöffnet werden konnte.</summary>
    public static string DescribeStartError(Exception ex, int port) => ex switch
    {
        SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse } =>
            $"Port {port} wird bereits von einem anderen Programm verwendet.",
        SocketException { SocketErrorCode: SocketError.AccessDenied } =>
            $"Zugriff auf Port {port} verweigert (Port ist evtl. von Windows reserviert).",
        _ => ex.Message
    };

    /// <summary>Adressen, unter denen der Server im lokalen Netzwerk erreichbar sein sollte.</summary>
    public static List<string> GetLocalIPv4Addresses()
    {
        var list = new List<string>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ua.Address))
                        list.Add(ua.Address.ToString());
                }
            }
        }
        catch
        {
            // Netzwerkinformationen nicht verfügbar
        }
        return list.Distinct().ToList();
    }

    // -----------------------------------------------------------------------
    // Verbindungen
    // -----------------------------------------------------------------------

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct);
            }
            catch
            {
                // Server wurde gestoppt (oder Socket-Fehler): Schleife beenden
                return;
            }

            if (!_clientSlots.Wait(0))
            {
                client.Dispose(); // zu viele gleichzeitige Verbindungen
                continue;
            }
            _ = HandleClientAsync(client, ct);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken serverCt)
    {
        try
        {
            using (client)
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(serverCt))
            {
                timeout.CancelAfter(RequestTimeout);
                var ct = timeout.Token;
                var stream = client.GetStream();

                string? header = await ReadRequestHeaderAsync(stream, ct);
                if (header is null)
                {
                    await WriteResponseAsync(stream, 400, "Bad Request", "text/plain; charset=utf-8",
                        Encoding.UTF8.GetBytes("Ungültige Anfrage"), false, ct);
                    return;
                }

                string[] parts = header.Split("\r\n", 2)[0].Split(' ');
                if (parts.Length != 3 || !parts[2].StartsWith("HTTP/1.", StringComparison.Ordinal))
                {
                    await WriteResponseAsync(stream, 400, "Bad Request", "text/plain; charset=utf-8",
                        Encoding.UTF8.GetBytes("Ungültige Anfrage"), false, ct);
                    return;
                }

                string method = parts[0];
                string path = parts[1];
                int q = path.IndexOf('?');
                if (q >= 0) path = path[..q];

                if (path == "/api/fetch")
                {
                    await HandleFetchAsync(stream, method, header, ct);
                    return;
                }

                bool head = method == "HEAD";
                if (method != "GET" && !head)
                {
                    await WriteResponseAsync(stream, 405, "Method Not Allowed", "text/plain; charset=utf-8",
                        Encoding.UTF8.GetBytes("Nur GET ist erlaubt"), false, ct, "Allow: GET, HEAD\r\n");
                    return;
                }

                switch (path)
                {
                    case "/":
                    case "/index.html":
                        await WriteResponseAsync(stream, 200, "OK", "text/html; charset=utf-8", WebPage.Html, head, ct);
                        break;
                    case "/api/data":
                        await WriteResponseAsync(stream, 200, "OK", "application/json; charset=utf-8", BuildDataJson(), head, ct);
                        break;
                    default:
                        await WriteResponseAsync(stream, 404, "Not Found", "text/plain; charset=utf-8",
                            Encoding.UTF8.GetBytes("Nicht gefunden"), head, ct);
                        break;
                }
            }
        }
        catch
        {
            // Verbindungsabbruch, Zeitüberschreitung oder Server gestoppt: nichts zu tun
        }
        finally
        {
            _clientSlots.Release();
        }
    }

    private async Task HandleFetchAsync(NetworkStream stream, string method, string header, CancellationToken ct)
    {
        if (method != "POST")
        {
            await WriteJsonAsync(stream, 405, "Method Not Allowed", new FetchResponse(405, "Nur POST ist erlaubt."), ct, "Allow: POST\r\n");
            return;
        }
        if (!HasHeader(header, FetchHeaderName))
        {
            await WriteJsonAsync(stream, 403, "Forbidden", new FetchResponse(403, "Abruf nur über die Weboberfläche möglich."), ct);
            return;
        }
        var handler = FetchRequested;
        if (handler is null)
        {
            await WriteJsonAsync(stream, 503, "Service Unavailable", new FetchResponse(503, "Abruf ist nicht verfügbar."), ct);
            return;
        }

        var result = await handler().WaitAsync(ct);
        string reason = result.StatusCode switch
        {
            202 => "Accepted",
            409 => "Conflict",
            429 => "Too Many Requests",
            503 => "Service Unavailable",
            _ => "OK"
        };
        string extra = result.RetryAfterSeconds is int s ? $"Retry-After: {s}\r\n" : "";
        await WriteJsonAsync(stream, result.StatusCode, reason, result, ct, extra);
    }

    /// <summary>Prüft, ob der Anfragekopf einen Header mit diesem Namen enthält (Groß-/Kleinschreibung egal).</summary>
    private static bool HasHeader(string header, string name)
    {
        foreach (string line in header.Split("\r\n").Skip(1))
        {
            int colon = line.IndexOf(':');
            if (colon > 0 && line[..colon].Trim().Equals(name, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static Task WriteJsonAsync(NetworkStream stream, int code, string reason, FetchResponse body,
        CancellationToken ct, string extraHeaders = "")
    {
        byte[] json = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(body);
        return WriteResponseAsync(stream, code, reason, "application/json; charset=utf-8", json, false, ct, extraHeaders);
    }

    /// <summary>Liest den Anfragekopf bis zur Leerzeile. Gibt null zurück, wenn er zu groß oder unvollständig ist.</summary>
    private static async Task<string?> ReadRequestHeaderAsync(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new byte[MaxRequestHeaderBytes];
        int length = 0;
        while (length < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(length), ct);
            if (read == 0) return null;
            length += read;
            int end = IndexOfHeaderEnd(buffer, length);
            if (end >= 0) return Encoding.ASCII.GetString(buffer, 0, end);
        }
        return null;
    }

    private static int IndexOfHeaderEnd(byte[] buffer, int length)
    {
        for (int i = 3; i < length; i++)
        {
            if (buffer[i - 3] == '\r' && buffer[i - 2] == '\n' && buffer[i - 1] == '\r' && buffer[i] == '\n')
                return i - 3;
        }
        return -1;
    }

    private byte[] BuildDataJson()
    {
        byte[] status = _statusJson;
        byte[] store = _storeJson;
        byte[] a = Encoding.UTF8.GetBytes("{\"Status\":");
        byte[] b = Encoding.UTF8.GetBytes(",\"Data\":");
        byte[] c = Encoding.UTF8.GetBytes("}");
        var result = new byte[a.Length + status.Length + b.Length + store.Length + c.Length];
        int pos = 0;
        foreach (var part in new[] { a, status, b, store, c })
        {
            Buffer.BlockCopy(part, 0, result, pos, part.Length);
            pos += part.Length;
        }
        return result;
    }

    private static async Task WriteResponseAsync(NetworkStream stream, int code, string reason, string contentType,
        byte[] body, bool headOnly, CancellationToken ct, string extraHeaders = "")
    {
        string header =
            $"HTTP/1.1 {code} {reason}\r\n" +
            $"Content-Type: {contentType}\r\n" +
            $"Content-Length: {body.Length}\r\n" +
            "Cache-Control: no-store\r\n" +
            "X-Content-Type-Options: nosniff\r\n" +
            extraHeaders +
            "Connection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(header), ct);
        if (!headOnly) await stream.WriteAsync(body, ct);
        await stream.FlushAsync(ct);
    }
}
