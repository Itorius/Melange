using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Melange.Mcp;

/// <summary>
/// The MCP server of the running app: Streamable HTTP on this computer only. Every request needs the token, so neither a web page nor another user can reach the project.
/// </summary>
public sealed class HttpAgentServer : IAsyncDisposable
{
    /// <summary>The port it takes when it is free, so that the address stays the same.</summary>
    public const int DefaultPort = 47820;

    private const string SessionHeader = "Mcp-Session-Id";
    private const int MaxSessions = 32;
    private const int MaxName = 40;
    private const long MaxBody = 4 * 1024 * 1024;

    private readonly HttpListener _listener;
    private readonly McpServerOptions _options;
    private volatile byte[] _authorization;
    private readonly ConcurrentDictionary<string, Session> _sessions = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _stop = new();
    private readonly TimeProvider _time;
    private readonly Task _accepting;
    private int _disposed;

    private HttpAgentServer(HttpListener listener, int port, bool isUsualPort, IAgentHost host, string token, TimeProvider time)
    {
        _listener = listener;
        _time = time;
        _options = AgentServer.Options(host);
        Port = port;
        IsUsualPort = isUsualPort;
        Token = token;
        _authorization = Authorization(token);
        _accepting = AcceptAsync();
    }

    public int Port { get; }

    /// <summary>Whether it has the port that was asked for, and so the address clients know.</summary>
    public bool IsUsualPort { get; }

    /// <summary>Where clients connect.</summary>
    public Uri Address => new($"http://127.0.0.1:{Port}/mcp");

    /// <summary>What clients send as a bearer token.</summary>
    public string Token { get; private set; }

    /// <summary>The name of the agent that asked for something last, and when; null before the first.</summary>
    public (string Name, DateTimeOffset At)? LastAgent { get; private set; }

    /// <summary>Raised on any thread when an agent asked for something.</summary>
    public event EventHandler? AgentSeen;

    /// <summary>Starts it on <paramref name="port"/>, or on any free port when that is taken.</summary>
    /// <param name="host">What agents work on.</param>
    /// <param name="port">The port; 0 for any.</param>
    /// <param name="token">The token of an earlier start, so that its clients still can connect; a new one when null.</param>
    /// <param name="time">The clock.</param>
    /// <exception cref="IOException">It could not listen on any port.</exception>
    public static HttpAgentServer Start(IAgentHost host, int port = DefaultPort, string? token = null, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        HttpListenerException? last = null;
        foreach (var candidate in new[] { port == 0 ? FreePort() : port, FreePort(), FreePort() })
        {
            var listener = new HttpListener { IgnoreWriteExceptions = true };
            listener.Prefixes.Add($"http://127.0.0.1:{candidate}/");
            try
            {
                listener.Start();
                return new HttpAgentServer(listener, candidate, port == 0 || candidate == port, host, token ?? CreateToken(), time ?? TimeProvider.System);
            }
            catch (HttpListenerException e)
            {
                last = e;
                listener.Close();
            }
        }

        throw new IOException($"Melange could not listen for agents: {last!.Message}", last);
    }

    /// <summary>Replaces the token; clients with the old one are refused from now on.</summary>
    public void ChangeToken()
    {
        Token = CreateToken();
        _authorization = Authorization(Token);
    }

    private static string CreateToken() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    private static byte[] Authorization(string token) => Encoding.UTF8.GetBytes($"Bearer {token}");

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _listener.Close(); // first and at once, so that the next server can have the port
        await _stop.CancelAsync().ConfigureAwait(false);
        await _accepting.ConfigureAwait(false);
        foreach (var session in _sessions.Values)
        {
            await session.DisposeAsync().ConfigureAwait(false);
        }

        _sessions.Clear();
        _stop.Dispose();
    }

    private static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                return; // closed
            }

            _ = Task.Run(() => AnswerAsync(context));
        }
    }

    private async Task AnswerAsync(HttpListenerContext context)
    {
        try
        {
            var refusal = Refusal(context.Request);
            if (refusal is { } status)
            {
                Finish(context.Response, status);
            }
            else if (context.Request.HttpMethod == "DELETE")
            {
                if (context.Request.Headers[SessionHeader] is { } id && _sessions.TryRemove(id, out var ended))
                {
                    await ended.DisposeAsync().ConfigureAwait(false);
                }

                Finish(context.Response, HttpStatusCode.OK);
            }
            else
            {
                await PostAsync(context).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or IOException or OperationCanceledException or InvalidOperationException)
        {
            // The client went away, or the server stops.
            context.Response.Abort();
        }
    }

    /// <summary>Why a request is not answered; null when it is.</summary>
    private HttpStatusCode? Refusal(HttpListenerRequest request)
    {
        // A page in a browser could be made to send requests here; it always says where it is from.
        if (request.Headers["Origin"] is not null || !request.IsLocal || request.UserHostName != $"127.0.0.1:{Port}")
        {
            return HttpStatusCode.Forbidden;
        }

        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(request.Headers["Authorization"] ?? ""), _authorization))
        {
            return HttpStatusCode.Unauthorized;
        }

        if (request.Url?.AbsolutePath != "/mcp")
        {
            return HttpStatusCode.NotFound;
        }

        // GET would open a stream for messages the server sends on its own; this one has none.
        return request.HttpMethod is "POST" or "DELETE" ? null : HttpStatusCode.MethodNotAllowed;
    }

    private async Task PostAsync(HttpListenerContext context)
    {
        var (request, response) = (context.Request, context.Response);
        if (await ReadAsync(request).ConfigureAwait(false) is not { } message)
        {
            Finish(response, HttpStatusCode.BadRequest);
            return;
        }

        Session? session;
        var isOwn = false;
        if (request.Headers[SessionHeader] is { } id && _sessions.TryGetValue(id, out session))
        {
            // Goes on.
        }
        else if (message is JsonRpcRequest { Method: RequestMethods.Initialize })
        {
            session = await StartSessionAsync().ConfigureAwait(false);
            response.Headers[SessionHeader] = session.Id;
        }
        else
        {
            // Later versions of the protocol have no sessions: each request stands on its own. So does one of a session from
            // before Melange was restarted, since not every client starts a new one when it is told that its own is gone.
            session = new Session(_options, stateless: true, _stop.Token);
            isOwn = true;
        }

        try
        {
            session.Used = _time.GetUtcNow();
            LastAgent = (NameIn(message) ?? session.Server.ClientInfo?.Title ?? session.Server.ClientInfo?.Name ?? "An agent", session.Used);
            AgentSeen?.Invoke(this, EventArgs.Empty);
            response.ContentType = "text/event-stream";
            response.Headers["Cache-Control"] = "no-cache";
            response.SendChunked = true;
            var answered = await session.Transport.HandlePostRequestAsync(message, response.OutputStream, _stop.Token).ConfigureAwait(false);
            if (answered)
            {
                response.Close();
            }
            else
            {
                response.SendChunked = false;
                Finish(response, HttpStatusCode.Accepted);
            }
        }
        finally
        {
            if (isOwn)
            {
                await session.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>What the client calls itself: when it starts a session, or in every request where there are none.</summary>
    private static string? NameIn(JsonRpcMessage message)
    {
        var info = message is JsonRpcRequest { Params: JsonObject parameters }
            ? parameters["clientInfo"] ?? (parameters["_meta"] as JsonObject)?[MetaKeys.ClientInfo]
            : null;
        return info is JsonObject client && (client["title"] ?? client["name"]) is JsonValue value && value.TryGetValue<string>(out var name) && !string.IsNullOrWhiteSpace(name)
            ? (name.Length > MaxName ? name[..MaxName] : name).ReplaceLineEndings(" ")
            : null;
    }

    private async Task<Session> StartSessionAsync()
    {
        // Clients rarely say that they leave, so the ones not heard of for longest make room.
        while (_sessions.Count >= MaxSessions && _sessions.Values.MinBy(s => s.Used) is { } oldest)
        {
            if (_sessions.TryRemove(oldest.Id, out _))
            {
                await oldest.DisposeAsync().ConfigureAwait(false);
            }
        }

        var session = new Session(_options, stateless: false, _stop.Token) { Used = _time.GetUtcNow() };
        _sessions[session.Id] = session;
        return session;
    }

    private static async Task<JsonRpcMessage?> ReadAsync(HttpListenerRequest request)
    {
        using var body = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int read;
        while ((read = await request.InputStream.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            if (body.Length + read > MaxBody)
            {
                return null;
            }

            body.Write(buffer, 0, read);
        }

        try
        {
            return JsonSerializer.Deserialize<JsonRpcMessage>(body.ToArray(), McpJsonUtilities.DefaultOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void Finish(HttpListenerResponse response, HttpStatusCode status)
    {
        response.StatusCode = (int)status;
        response.ContentType = null;
        response.ContentLength64 = 0;
        response.Close();
    }

    /// <summary>One client.</summary>
    private sealed class Session : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop;
        private readonly Task _running;

        public Session(McpServerOptions options, bool stateless, CancellationToken stop)
        {
            Transport = new StreamableHttpServerTransport { Stateless = stateless, SessionId = stateless ? null : Id };
            Server = McpServer.Create(Transport, options);
            _stop = CancellationTokenSource.CreateLinkedTokenSource(stop);
            _running = Server.RunAsync(_stop.Token);
        }

        public string Id { get; } = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

        public StreamableHttpServerTransport Transport { get; }

        public McpServer Server { get; }

        public DateTimeOffset Used { get; set; }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync().ConfigureAwait(false);
            await Transport.DisposeAsync().ConfigureAwait(false);
            try
            {
                await _running.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Stopped.
            }

            await Server.DisposeAsync().ConfigureAwait(false);
            _stop.Dispose();
        }
    }
}
