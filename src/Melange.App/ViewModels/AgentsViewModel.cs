using System.Text.Json;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Melange.App.Services;
using Melange.Mcp;

namespace Melange.App.ViewModels;

/// <summary>
/// Lets AI agents work in the open project (docs/architecture/10-automation-mcp.md): switches the server on and off, says how to
/// connect, and shows in the status bar that it is on and who used it.
/// </summary>
public sealed partial class AgentsViewModel : ObservableObject, IAsyncDisposable
{
    /// <summary>An agent counts as at work for this long after it asked for something.</summary>
    private static readonly TimeSpan Recent = TimeSpan.FromMinutes(2);

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    private readonly Func<string?, HttpAgentServer> _start;
    private readonly Func<string, string?> _protect;
    private string? _key;
    private readonly SettingsService? _settings;
    private readonly TimeProvider _time;
    private readonly DispatcherTimer _clock;
    private HttpAgentServer? _server;

    /// <param name="start">Starts the server with a key, or with a new one when null.</param>
    /// <param name="settings">Where the choice is kept; none in tests that do not need it.</param>
    /// <param name="time">The clock.</param>
    /// <param name="protect">Encrypts the key for the settings; null from it when it cannot be kept.</param>
    /// <param name="unprotect">Decrypts it.</param>
    public AgentsViewModel(
        Func<string?, HttpAgentServer> start,
        SettingsService? settings = null,
        TimeProvider? time = null,
        Func<string, string?>? protect = null,
        Func<string?, string?>? unprotect = null)
    {
        _start = start ?? throw new ArgumentNullException(nameof(start));
        _settings = settings;
        _time = time ?? TimeProvider.System;
        _protect = protect ?? SecretProtection.Protect;
        _key = (unprotect ?? SecretProtection.Unprotect)(settings?.Current.AgentKey);
        _clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        _clock.Tick += (_, _) => UpdateStatus();
        IsOn = settings?.Current.ServesAgents ?? false;
    }

    /// <summary>Puts a text on the clipboard, given by the window.</summary>
    public Func<string, Task>? Copy { get; set; }

    /// <summary>Whether agents can connect.</summary>
    [ObservableProperty]
    public partial bool IsOn { get; set; }

    /// <summary>Why the server did not start; null when it did, or is off.</summary>
    [ObservableProperty]
    public partial string? Error { get; private set; }

    /// <summary>Where agents connect; null while they cannot.</summary>
    public string? Address => _server?.Address.ToString();

    /// <summary>How long a client stays connected, or why this window has another address than usual.</summary>
    [ObservableProperty]
    public partial string? Hint { get; private set; }

    public bool IsServing => _server is not null;

    /// <summary>For the status bar, such as "Claude Code is working here"; empty while agents cannot connect.</summary>
    [ObservableProperty]
    public partial string Status { get; private set; } = "";

    /// <summary>Whether an agent asked for something just now.</summary>
    [ObservableProperty]
    public partial bool IsAgentActive { get; private set; }

    /// <summary>Adds Melange to Claude Code.</summary>
    public string? Command => _server is null ? null : $"claude mcp add --transport http melange {Address} --header \"Authorization: Bearer {_server.Token}\"";

    /// <summary>The same for clients with a configuration file.</summary>
    public string? Configuration => _server is null ? null : JsonSerializer.Serialize(
        new { mcpServers = new { melange = new { type = "http", url = Address, headers = new Dictionary<string, string> { ["Authorization"] = $"Bearer {_server.Token}" } } } },
        Indented);

    public async ValueTask DisposeAsync()
    {
        _clock.Stop();
        if (_server is { } server)
        {
            _server = null;
            server.AgentSeen -= OnAgentSeen;
            await server.DisposeAsync().ConfigureAwait(false);
        }
    }

    partial void OnIsOnChanged(bool value)
    {
        if (_settings is not null && _settings.Current.ServesAgents != value)
        {
            _settings.Update(s => s.ServesAgents = value);
        }

        Error = null;
        if (!value)
        {
            _ = DisposeAsync().AsTask();
        }
        else if (_server is null)
        {
            try
            {
                _server = _start(_key);
                _server.AgentSeen += OnAgentSeen;
                _clock.Start();
                KeepKey();
            }
            catch (IOException e)
            {
                Error = e.Message;
            }
        }

        OnPropertyChanged(nameof(IsServing));
        OnPropertyChanged(nameof(Address));
        CopyCommandCommand.NotifyCanExecuteChanged();
        CopyConfigurationCommand.NotifyCanExecuteChanged();
        NewKeyCommand.NotifyCanExecuteChanged();
        UpdateStatus();
    }

    private void OnAgentSeen(object? sender, EventArgs e) => Dispatcher.UIThread.Post(UpdateStatus);

    private void UpdateStatus()
    {
        var agent = _server?.LastAgent;
        IsAgentActive = agent is { } last && _time.GetUtcNow() - last.At < Recent;
        Status = _server is null ? "" : IsAgentActive ? $"{agent!.Value.Name} is working here" : "Agents can connect";
    }

    [RelayCommand(CanExecute = nameof(IsServing))]
    private Task CopyCommandAsync() => CopyAsync(Command);

    [RelayCommand(CanExecute = nameof(IsServing))]
    private Task CopyConfigurationAsync() => CopyAsync(Configuration);

    /// <summary>Locks out every agent that has the key.</summary>
    [RelayCommand(CanExecute = nameof(IsServing))]
    private void NewKey()
    {
        _server!.ChangeToken();
        KeepKey();
    }

    private void KeepKey()
    {
        if (_server!.Token != _key)
        {
            _key = _server.Token;
            _settings?.Update(s => s.AgentKey = _protect(_key));
        }

        Hint = !_server.IsUsualPort ? "The usual address is taken, probably by another Melange window. Agents set up before reach that one; this address is only for now."
            : _settings?.Current.AgentKey is not null ? "Set an agent up once: the address and the key stay the same when Melange restarts. Both buttons copy the key, so give it only to an agent you want in your projects."
            : "The key cannot be stored safely on this system, so it is new each time Melange starts. Both buttons copy it.";
    }

    private Task CopyAsync(string? text) => text is not null && Copy is { } copy ? copy(text) : Task.CompletedTask;
}
