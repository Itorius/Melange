using Melange.Application.Settings;

namespace Melange.Application.Tests;

public sealed class SettingsStoreTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("melange-settings-").FullName;

    private string FilePath => Path.Combine(_folder, "sub", SettingsStore.FileName);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void A_missing_file_gives_the_defaults_without_a_warning()
    {
        var result = new SettingsStore(FilePath).Load();

        Assert.Null(result.Warning);
        Assert.Equal(ThemePreference.System, result.Settings.Theme);
        Assert.Equal(1.0, result.Settings.UiScale);
        Assert.Empty(result.Settings.RecentFiles);
        Assert.Null(result.Settings.Window);
    }

    [Fact]
    public void Settings_round_trip()
    {
        var store = new SettingsStore(FilePath);
        var settings = new UserSettings
        {
            Theme = ThemePreference.Dark,
            UiScale = 1.25,
            Window = new WindowPlacement(10, 20, 1300, 850, IsMaximized: true),
            DockLayout = "{\"panes\":[]}",
            LTspiceLibraryFolder = Path.Combine(_folder, "lib"),
            LTspiceExecutable = Path.Combine(_folder, "LTspice.exe"),
        };
        settings.KeyBindings["view.commandPalette"] = "Ctrl+Shift+P";
        settings.AddRecentFile(Path.Combine(_folder, "a.raw"));

        store.Save(settings);
        var loaded = store.Load();

        Assert.Null(loaded.Warning);
        Assert.Equal(ThemePreference.Dark, loaded.Settings.Theme);
        Assert.Equal(1.25, loaded.Settings.UiScale);
        Assert.Equal(settings.Window, loaded.Settings.Window);
        Assert.Equal(settings.RecentFiles, loaded.Settings.RecentFiles);
        Assert.Equal("Ctrl+Shift+P", loaded.Settings.KeyBindings["view.commandPalette"]);
        Assert.Equal(settings.DockLayout, loaded.Settings.DockLayout);
        Assert.Equal(settings.LTspiceLibraryFolder, loaded.Settings.LTspiceLibraryFolder);
        Assert.Equal(settings.LTspiceExecutable, loaded.Settings.LTspiceExecutable);
        Assert.Contains("\"theme\": \"dark\"", File.ReadAllText(FilePath), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{\"uiScale\": \"big\"}")]
    public void A_corrupt_file_gives_the_defaults_and_is_kept_aside(string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, content);

        var result = new SettingsStore(FilePath).Load();

        Assert.NotNull(result.Warning);
        Assert.Equal(ThemePreference.System, result.Settings.Theme);
        Assert.Equal(content, File.ReadAllText(FilePath + ".bad"));
    }

    [Fact]
    public void Out_of_range_values_are_brought_into_range()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, """
            {
              "version": 1,
              "theme": "light",
              "uiScale": 7,
              "plotInterval": 0,
              "plotLimit": 99999999,
              "window": { "x": 0, "y": 0, "width": 3, "height": 2, "isMaximized": false },
              "recentFiles": ["a.raw", "", "a.raw", "b.raw"],
              "futureSetting": 42
            }
            """);

        var result = new SettingsStore(FilePath).Load();

        Assert.Null(result.Warning);
        Assert.Equal(ThemePreference.Light, result.Settings.Theme);
        Assert.Equal(UserSettings.MaxUiScale, result.Settings.UiScale);
        Assert.Equal((UserSettings.MinPlotInterval, UserSettings.MaxPlotLimit), (result.Settings.PlotInterval, result.Settings.PlotLimit));
        Assert.Null(result.Settings.Window);
        Assert.Equal(["a.raw", "b.raw"], result.Settings.RecentFiles);
    }

    [Fact]
    public void Saving_leaves_no_temporary_file()
    {
        var store = new SettingsStore(FilePath);
        store.Save(new UserSettings());
        store.Save(new UserSettings { Theme = ThemePreference.Light });

        Assert.Equal([SettingsStore.FileName], Directory.GetFiles(Path.GetDirectoryName(FilePath)!).Select(Path.GetFileName));
        Assert.Equal(ThemePreference.Light, store.Load().Settings.Theme);
    }

    [Fact]
    public void Recent_files_are_most_recent_first_without_duplicates_and_capped()
    {
        var settings = new UserSettings();
        for (var i = 0; i < UserSettings.MaxRecentFiles + 3; i++)
        {
            settings.AddRecentFile(Path.Combine(_folder, $"{i}.raw"));
        }

        settings.AddRecentFile(Path.Combine(_folder, "5.raw"));

        Assert.Equal(UserSettings.MaxRecentFiles, settings.RecentFiles.Count);
        Assert.Equal(Path.Combine(_folder, "5.raw"), settings.RecentFiles[0]);
        Assert.Equal(Path.Combine(_folder, "12.raw"), settings.RecentFiles[1]);
        Assert.Single(settings.RecentFiles, p => p.EndsWith("5.raw", StringComparison.Ordinal));
        Assert.True(settings.RemoveRecentFile(Path.Combine(_folder, "5.raw")));
        Assert.DoesNotContain(Path.Combine(_folder, "5.raw"), settings.RecentFiles);
    }

    [Fact]
    public void The_default_path_is_in_the_users_config_folder()
    {
        var path = SettingsStore.DefaultPath();

        Assert.Equal(SettingsStore.FileName, Path.GetFileName(path));
        Assert.True(Path.IsPathRooted(path));
        Assert.Contains("elange", path, StringComparison.Ordinal);
    }

    [Fact]
    public void The_state_folder_is_per_user_and_not_the_settings_file()
    {
        var state = AppFolders.State();

        Assert.True(Path.IsPathRooted(state));
        Assert.NotEqual(Path.GetDirectoryName(SettingsStore.DefaultPath()), state);
    }
}
