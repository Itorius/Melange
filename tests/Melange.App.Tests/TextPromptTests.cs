using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Melange.App.Views;
using Melange.App.Workbench;
using Melange.Controls.Schematic;
using Melange.Core.Geometry;
using Melange.Schematic;

namespace Melange.App.Tests;

/// <summary>The canvas's own question for a name or text, which other tests replace with <see cref="SchematicCanvas.TextPrompt"/>.</summary>
public sealed class TextPromptTests
{
    [Fact]
    public Task Place_a_port_by_typing_its_name() => PlaceAsync(PhysicalKey.H, "clk", RawInputModifiers.None, sheet => Assert.Equal("clk", Assert.Single(sheet.Ports).Name));

    [Fact]
    public Task Place_a_net_label_by_typing_its_name() => PlaceAsync(PhysicalKey.L, "out", RawInputModifiers.None, sheet => Assert.Equal("out", Assert.Single(sheet.Objects.Values.OfType<NetLabel>()).Name));

    [Fact]
    public Task Place_a_comment_with_ctrl_enter() => PlaceAsync(PhysicalKey.T, "note", RawInputModifiers.Control, sheet => Assert.Equal("note", Assert.Single(sheet.Objects.Values.OfType<TextItem>()).Text));

    [Fact]
    public Task Escape_places_no_port() => PlaceAsync(PhysicalKey.H, null, RawInputModifiers.None, sheet => Assert.Empty(sheet.Ports));

    /// <summary>Clicks with the tool of <paramref name="tool"/>, then answers the question; null cancels it.</summary>
    private static Task PlaceAsync(PhysicalKey tool, string? answer, RawInputModifiers modifiers, Action<Sheet> check) => Headless.RunAsync(() =>
    {
        var window = new MainWindow { Width = 1280, Height = 800 };
        window.Show();
        window.Workbench.Show(WorkbenchIds.SchematicDocument);
        window.Settle();
        var canvas = window.Named<SchematicCanvas>("Canvas");
        canvas.Focus();
        window.KeyPressQwerty(tool, RawInputModifiers.None);
        var at = canvas.TranslatePoint(canvas.View.ToScreen(new GridPoint(64, 64)), window)!.Value;
        window.MouseMove(at);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        window.Settle();

        // The question may be in a window of its own.
        var box = Assert.IsType<TextBox>(window.FocusManager!.GetFocusedElement());
        var prompt = TopLevel.GetTopLevel(box)!;
        if (answer is not null)
        {
            prompt.KeyTextInput(answer);
        }

        prompt.KeyPressQwerty(answer is null ? PhysicalKey.Escape : PhysicalKey.Enter, modifiers);
        window.Settle();

        Assert.Null(window.Editor.Error);
        check(window.Editor.Sheet!);
        window.Close();
    });
}
