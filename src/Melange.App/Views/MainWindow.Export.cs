using Melange.App.Services;
using Melange.App.ViewModels;
using Melange.App.Workbench;
using Melange.Application.Export;
using Melange.Controls.Export;
using Melange.Controls.Schematic;
using Melange.Core.Diagnostics;
using Melange.Results;
using Melange.Simulators.LTspice;

namespace Melange.App.Views;

/// <summary>Exports: the schematic as a picture or for LTspice, plots as pictures, and their data as CSV or Touchstone.</summary>
public sealed partial class MainWindow
{
    private static readonly ExportFileType Pdf = new("PDF document", ".pdf");
    private static readonly ExportFileType Svg = new("SVG image", ".svg");
    private static readonly ExportFileType Png = new("PNG image", ".png");
    private static readonly ExportFileType Csv = new("CSV table", ".csv");
    private static readonly ExportFileType LTspice = new("LTspice schematic", ".asc");

    /// <summary>Asks whether files next to the exported one may be replaced. Tests replace it.</summary>
    public Func<IReadOnlyList<string>, Task<bool>> ConfirmReplace { get; set; }

    private async Task<bool> AskReplaceAsync(IReadOnlyList<string> files) =>
        await ChoiceDialog.AskAsync(
            this,
            "Melange",
            files.Count == 1 ? $"Replace {files[0]}?" : $"Replace {files.Count} files?",
            $"The export writes more files next to the one you chose, and the folder has other files with these names: {string.Join(", ", files)}.",
            "Replace",
            "Cancel").ConfigureAwait(true) == 0;

    /// <summary>
    /// Exports the schematic as a PDF with a page for every sheet, or the sheet that is shown as an image; false when
    /// cancelled or it failed.
    /// </summary>
    public async Task<bool> ExportSchematicAsync()
    {
        var name = Editor.ProjectName;
        var sheets = Editor.Session.Schematic.Sheets;
        if (sheets.All(s => s.Objects.Count == 0))
        {
            return NothingToExport("The schematic is empty.");
        }

        if (await PickAsync("Export schematic", name, [Pdf, Svg, Png]).ConfigureAwait(true) is not { } path)
        {
            return false;
        }

        if (IsType(path, Pdf))
        {
            var pages = sheets
                .Select(s => SchematicCanvas.PictureOf(s, Editor.Catalog, sheets.Count == 1 ? name : $"{name} - {s.Name}"))
                .OfType<Picture>()
                .ToList();
            return await WriteAsync(path, output => PictureFile.WritePdfPages(output, name, pages)).ConfigureAwait(true);
        }

        var shown = Editor.Sheet ?? sheets[0];
        if (SchematicCanvas.PictureOf(shown, Editor.Catalog, sheets.Count == 1 ? name : $"{name} - {shown.Name}") is not { } picture)
        {
            return NothingToExport($"The sheet {shown.Name} is empty.");
        }

        return await WriteAsync(path, output => WriteImage(output, picture, path)).ConfigureAwait(true);
    }

    /// <summary>
    /// Exports the project as an LTspice schematic with the symbols and blocks it needs. What was not carried over goes to
    /// the Problems pane. False when cancelled or it failed.
    /// </summary>
    public async Task<bool> ExportLTspiceAsync()
    {
        if (await PickAsync("Export for LTspice", Editor.ProjectName, [LTspice]).ConfigureAwait(true) is not { } path)
        {
            return false;
        }

        var (project, library, folder) = (Editor.Session.Project, Editor.Library, Path.GetDirectoryName(Path.GetFullPath(path))!);
        LTspiceExportResult export;
        try
        {
            IReadOnlyList<string> conflicts;
            (export, conflicts) = await Task.Run(() =>
            {
                var made = LTspiceExport.Create(project, library, new LTspiceDialect(), Path.GetFileNameWithoutExtension(path));
                return (made, made.Conflicts(folder));
            }).ConfigureAwait(true);
            if (conflicts.Count > 0 && !await ConfirmReplace(conflicts).ConfigureAwait(true))
            {
                return false;
            }

            await Task.Run(() => export.Write(folder)).ConfigureAwait(true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return ExportFailed(path, e);
        }

        ViewModel?.ShowError(null);
        Editor.ImportReport = export.Report;
        var others = export.Files.Count - 1;
        var files = others == 0 ? "" : $"It needs the {(others == 1 ? "file" : $"{others} files")} next to it, so keep them together. ";
        if (export.Report.Any(d => d.Severity == DiagnosticSeverity.Warning))
        {
            Workbench.Show(WorkbenchIds.Problems);
            ViewModel?.Notifications.Warning($"Exported {Path.GetFileName(path)}", files + "Some of it could not be carried over. The Problems pane lists what.");
        }
        else
        {
            ViewModel?.Notifications.Success($"Exported {Path.GetFileName(path)}", files.Length == 0 ? null : files.TrimEnd());
        }

        return true;
    }

    /// <summary>Exports the plot as it looks now, in light colours; false when cancelled or it failed.</summary>
    public async Task<bool> ExportPlotAsync()
    {
        if (ActivePlotView is not { DataContext: PlotViewModel { HasPicture: true } plot } view)
        {
            return NothingToExport("Show a plot with at least one trace first.");
        }

        // Taken before asking for the file: a run that is going on would change it meanwhile.
        var name = NameOf(plot);
        var picture = view.ToPicture(name);
        return await PickAsync("Export plot", name, [Png, Svg, Pdf]).ConfigureAwait(true) is { } path
            && await WriteAsync(path, output => WriteImage(output, picture, path)).ConfigureAwait(true);
    }

    /// <summary>Exports all samples of the plotted traces, or a table of values; false when cancelled or it failed.</summary>
    public async Task<bool> ExportCsvAsync()
    {
        if (ActivePlot is not { HasCsv: true } plot)
        {
            return NothingToExport("Plot at least one trace first.");
        }

        var write = plot.PrepareCsv();
        var note = plot.ComparisonNote is null ? null : "The run it is compared with is not in it.";
        return await PickAsync("Export plotted data", NameOf(plot), [Csv]).ConfigureAwait(true) is { } path
            && await WriteAsync(path, write, note).ConfigureAwait(true);
    }

    /// <summary>
    /// Exports the S-parameters that are shown as a Touchstone file, or of a sweep a file for each run that is drawn; false when
    /// cancelled or it failed.
    /// </summary>
    public async Task<bool> ExportTouchstoneAsync()
    {
        if (Results.Current is not { Dataset: var dataset } || Results.SelectedPlot is not { } shown || Touchstone.PlotOf(dataset) is not { PointCount: > 0 } plot)
        {
            return NothingToExport("Run an S-parameter profile first.");
        }

        var name = NameOf(shown);
        var runs = shown.IsStepped ? shown.Steps.Where(s => s.IsSelected).Select(s => (s.Step.Index, s.Label)).ToList() : [.. plot.Steps.Select(s => (s.Index, Label: ""))];
        if (runs.Count == 0)
        {
            return NothingToExport("Choose at least one run of the sweep.");
        }

        var type = new ExportFileType("Touchstone file", Touchstone.Extension(SParameterVectors.PortCount(plot)));
        if (await PickAsync("Export S-parameters", name, [type]).ConfigureAwait(true) is not { } path)
        {
            return false;
        }

        // The format holds one run.
        var files = runs.Count == 1 ? [path] : runs.Select(r => Path.ChangeExtension(path, null) + $"_{r.Index + 1}{type.Extension}").ToList();
        if (runs.Count > 1 && files.Where(File.Exists).Select(f => Path.GetFileName(f)).ToList() is { Count: > 0 } conflicts && !await ConfirmReplace(conflicts).ConfigureAwait(true))
        {
            return false;
        }

        var notes = new List<string>();
        if (dataset.PortImpedances.Count == 0)
        {
            notes.Add($"The results do not say the impedance of the ports, so the file says {Touchstone.DefaultImpedance:0} Ω.");
        }
        else if (dataset.PortImpedances.Distinct().Count() > 1)
        {
            notes.Add("The ports have different impedances, which the format cannot hold, so all were converted to that of port 1.");
        }

        foreach (var ((index, label), file) in runs.Zip(files))
        {
            string[] comments = label.Length == 0 ? [name] : [name, label];
            if (!await WriteAsync(file, output => Touchstone.Write(output, dataset, index, comments), file == files[^1] ? string.Join(' ', notes) : null, notify: file == files[^1]).ConfigureAwait(true))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>What a plot is of: the project and the profile, or the result file.</summary>
    private string NameOf(PlotViewModel plot)
    {
        var name = Results.Current switch
        {
            { Source: ResultsSource.File } file => Path.GetFileNameWithoutExtension(file.Profile),
            { } run => $"{Editor.ProjectName} - {run.Profile}",
            null => "Plot",
        };
        return plot.IsSpectrum ? name + " spectrum" : plot.ShowsNyquist ? name + (plot.Smith is null ? " Nyquist" : " Smith chart") : name;
    }

    private async Task<string?> PickAsync(string title, string name, IReadOnlyList<ExportFileType> types)
    {
        if (ViewModel?.Dialogs is not { } dialogs)
        {
            return null;
        }

        var suggested = string.Join('_', name.Split(Path.GetInvalidFileNameChars()));
        var path = await dialogs.PickExportFileAsync(title, suggested, types).ConfigureAwait(true);
        return path is null || types.Any(t => IsType(path, t)) ? path : path + types[0].Extension;
    }

    private static bool IsType(string path, ExportFileType type) => path.EndsWith(type.Extension, StringComparison.OrdinalIgnoreCase);

    private static void WriteImage(Stream output, Picture picture, string path)
    {
        if (IsType(path, Svg))
        {
            PictureFile.WriteSvg(output, picture);
        }
        else if (IsType(path, Png))
        {
            PictureFile.WritePng(output, picture);
        }
        else
        {
            PictureFile.WritePdf(output, picture);
        }
    }

    /// <summary>Writes a file off the UI thread and says how it went.</summary>
    private async Task<bool> WriteAsync(string path, Action<Stream> write, string? note = null, bool notify = true)
    {
        try
        {
            await Task.Run(() => OutputFile.Write(path, write)).ConfigureAwait(true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or RawFormatException or ObjectDisposedException)
        {
            return ExportFailed(path, e);
        }

        ViewModel?.ShowError(null);
        if (notify)
        {
            ViewModel?.Notifications.Success($"Exported {Path.GetFileName(path)}", string.IsNullOrEmpty(note) ? null : note);
        }

        return true;
    }

    private bool ExportFailed(string path, Exception e)
    {
        ViewModel?.ShowError($"Could not export {Path.GetFileName(path)}: {(e is ObjectDisposedException ? "the results were closed meanwhile." : e.Message)}");
        return false;
    }

    private bool NothingToExport(string why)
    {
        ViewModel?.Notifications.Info("Nothing to export", why);
        return false;
    }
}
