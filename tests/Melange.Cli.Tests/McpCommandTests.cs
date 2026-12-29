using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Melange.Cli.Tests;

/// <summary><c>melange mcp</c> as an agent starts it: a process of its own, spoken to over standard input and output.</summary>
public class McpCommandTests
{
    [Fact]
    public async Task Serves_the_only_project_of_a_folder()
    {
        var cancellation = TestContext.Current.CancellationToken;
        await using var client = await McpClient.CreateAsync(
            new StdioClientTransport(new StdioClientTransportOptions
            {
                Command = "dotnet",
                Arguments = [typeof(CliApp).Assembly.Location, "mcp", "--project", Repo.Path("samples", "rc-lowpass")],
            }),
            cancellationToken: cancellation);

        Assert.Equal("melange", client.ServerInfo?.Name);
        var project = await client.CallToolAsync("get_project", cancellationToken: cancellation);
        Assert.Contains("rc-lowpass", Assert.IsType<TextContentBlock>(Assert.Single(project.Content)).Text, StringComparison.Ordinal);

        // Fonts and drawing libraries come with the process too.
        var picture = await client.CallToolAsync("render_sheet", cancellationToken: cancellation);
        Assert.IsType<ImageContentBlock>(Assert.Single(picture.Content));
    }

    [Theory]
    [InlineData(CliApp.Usage, "mcp|project")]
    [InlineData(CliApp.Usage, "mcp|--port|80")]
    [InlineData(CliApp.Failure, "mcp|--project|/nowhere/at/all")]
    public async Task Wrong_arguments_end_it_at_once(int exit, string args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        Assert.Equal(exit, await CliApp.RunAsync(args.Split('|'), output, error, TestContext.Current.CancellationToken));
        Assert.Equal("", output.ToString());
        Assert.NotEqual("", error.ToString());
    }
}
