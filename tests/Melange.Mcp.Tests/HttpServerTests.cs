using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Melange.Library.Sources;
using Melange.Application;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Melange.Mcp.Tests;

/// <summary>The server of the running app: who may talk to it, and that an MCP client can.</summary>
public sealed class HttpServerTests : IAsyncLifetime
{
    private const string Ping = """{"jsonrpc":"2.0","id":1,"method":"ping"}""";

    private readonly string _folder = Directory.CreateTempSubdirectory("melange-mcp-").FullName;
    private HeadlessHost _host = null!;
    private HttpAgentServer _server = null!;

    public ValueTask InitializeAsync()
    {
        _host = new HeadlessHost(_folder, LibraryCatalog.CreateBasic(), new SimulatorRegistry([new FakeBackend()]));
        _server = HttpAgentServer.Start(_host, port: 0);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _server.DisposeAsync();
        _host.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private Task<McpClient> ConnectAsync(HttpAgentServer server, string name = "Tester", string? protocol = null) => McpClient.CreateAsync(
        new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = server.Address,
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {server.Token}" },
        }),
        new McpClientOptions { ClientInfo = new Implementation { Name = name, Version = "1" }, ProtocolVersion = protocol },
        cancellationToken: TestContext.Current.CancellationToken);

    /// <param name="protocol">With sessions, or the client's own choice, which has none.</param>
    [Theory]
    [InlineData("2025-06-18")]
    [InlineData(null)]
    public async Task Clients_connect_and_share_the_project(string? protocol)
    {
        var cancellation = TestContext.Current.CancellationToken;
        await using var one = await ConnectAsync(_server, "One", protocol);
        await using var two = await ConnectAsync(_server, "Two", protocol);

        await one.CallToolAsync("open_project", new Dictionary<string, object?> { ["path"] = "rc", ["create"] = true }, cancellationToken: cancellation);
        await one.CallToolAsync("place_component", new Dictionary<string, object?> { ["part"] = "melange-basic:resistor" }, cancellationToken: cancellation);
        var sheet = await two.CallToolAsync("get_sheet", cancellationToken: cancellation);

        Assert.Contains("\"R1\"", Agent.Text(sheet), StringComparison.Ordinal);
        Assert.Equal("Two", _server.LastAgent?.Name);
    }

    [Fact]
    public async Task Only_requests_with_the_token_from_this_computer_are_answered()
    {
        using var client = new HttpClient();

        async Task<HttpStatusCode> Send(Action<HttpRequestMessage>? change = null, HttpMethod? method = null, string body = Ping)
        {
            using var request = new HttpRequestMessage(method ?? HttpMethod.Post, _server.Address);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _server.Token);
            request.Headers.Accept.ParseAdd("application/json, text/event-stream");
            if (request.Method == HttpMethod.Post)
            {
                request.Content = new StringContent(body, Encoding.UTF8, "application/json");
            }

            change?.Invoke(request);
            using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
            return response.StatusCode;
        }

        Assert.Equal(HttpStatusCode.Unauthorized, await Send(r => r.Headers.Authorization = null));
        Assert.Equal(HttpStatusCode.Unauthorized, await Send(r => r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "guess")));
        Assert.Equal(HttpStatusCode.Forbidden, await Send(r => r.Headers.Add("Origin", "https://example.com")));
        Assert.NotEqual(HttpStatusCode.OK, await Send(r => r.Headers.Host = $"example.com:{_server.Port}"));
        Assert.Equal(HttpStatusCode.NotFound, await Send(r => r.RequestUri = new Uri(_server.Address, "/other")));
        Assert.Equal(HttpStatusCode.MethodNotAllowed, await Send(method: HttpMethod.Get));
        Assert.Equal(HttpStatusCode.MethodNotAllowed, await Send(method: HttpMethod.Options));
        Assert.Equal(HttpStatusCode.BadRequest, await Send(body: "nonsense"));
        Assert.Equal(HttpStatusCode.BadRequest, await Send(body: new string(' ', 5_000_000)));
    }

    [Fact]
    public async Task A_taken_port_is_no_problem_and_each_server_has_its_own_token()
    {
        await using var second = HttpAgentServer.Start(_host, _server.Port);

        Assert.NotEqual(_server.Port, second.Port);
        Assert.False(second.IsUsualPort);
        Assert.NotEqual(_server.Token, second.Token);
        await using var client = await ConnectAsync(second);
        Assert.NotEmpty(await client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken));
    }

    /// <param name="protocol">With sessions, or the client's own choice, which has none.</param>
    [Theory]
    [InlineData("2025-06-18")]
    [InlineData(null)]
    public async Task A_client_goes_on_after_a_restart_with_the_same_token(string? protocol)
    {
        var arguments = new Dictionary<string, object?> { ["path"] = "rc", ["create"] = true };
        var (port, token) = (_server.Port, _server.Token);
        await using var client = await ConnectAsync(_server, protocol: protocol);
        await client.CallToolAsync("open_project", arguments, cancellationToken: TestContext.Current.CancellationToken);

        var stopping = _server.DisposeAsync();
        _server = HttpAgentServer.Start(_host, port, token);
        await stopping;
        Assert.True(_server.IsUsualPort);
        var sheet = await client.CallToolAsync("get_sheet", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Contains("Main", Agent.Text(sheet), StringComparison.Ordinal);

        _server.ChangeToken();
        await Assert.ThrowsAnyAsync<Exception>(() => client.CallToolAsync("get_sheet", cancellationToken: TestContext.Current.CancellationToken).AsTask());
    }

    [Fact]
    public async Task Stopping_ends_calls_that_go_on()
    {
        await using var client = await ConnectAsync(_server);
        await _server.DisposeAsync();

        await Assert.ThrowsAnyAsync<Exception>(() => client.CallToolAsync("get_project", cancellationToken: TestContext.Current.CancellationToken).AsTask());
    }
}
