using System.Collections.Immutable;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Melange.Application.Models;
using Melange.Core;
using Melange.Core.Geometry;
using Melange.IO;
using Melange.Library.CodeBlocks;
using Melange.Library.Sources;
using Melange.Netlist;
using Melange.Schematic;
using Melange.Simulation;

namespace Melange.App.ViewModels;

/// <summary>
/// The source of a code block, in C++ or Verilog, in the part editor. It is a file of the project that other programs edit too, so saving writes the file, and that is
/// no undo step.
/// </summary>
public sealed partial class PartEditorViewModel
{
    private const int CodeKind = 3;
    private const int VerilogKind = 4;

    // The source and the files it includes, as they are being edited, and as they were read.
    private ImmutableArray<CodeFile> _code = [];
    private ImmutableArray<CodeFile> _codeBefore = [];
    private CodeBlock? _block;
    private bool _changedOutside;

    /// <summary>Asks whether the code that came with the project may be compiled.</summary>
    public Func<IReadOnlyList<string>, Task<bool>>? AgreeToCode { get; set; }

    /// <summary>Told that the code in the project is the user's own.</summary>
    public Action? TrustCode { get; set; }

    public Func<CodeBlock, CancellationToken, Task<CompilerBuild>>? CompileCode { get; set; }

    /// <summary>Saves a project that has no folder yet; false when the user did not want to.</summary>
    public Func<Task<bool>>? SaveProject { get; set; }

    /// <summary>Opens a file with the program that the user has for it.</summary>
    public Func<string, Task>? OpenFile { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCompiler), nameof(HasSymbolChoice), nameof(CanOpenOutside))]
    [NotifyCanExecuteChangedFor(nameof(OpenOutsideCommand))]
    public partial bool IsCode { get; private set; }

    /// <summary>Whether a compiler can say more about the text.</summary>
    public bool HasCompiler => IsVerilogA || IsCode;

    /// <summary>A code block has its pins where the source says.</summary>
    public bool HasSymbolChoice => !IsCode;

    /// <summary>Whether there is a file that another program can open.</summary>
    public bool CanOpenOutside => IsCode && !IsNew;

    private string? EditCode(ComponentRef reference)
    {
        if (_editor.Session.Schematic.Code.Find(f => f.Name.Equals(reference.Name, StringComparison.OrdinalIgnoreCase)) is not { } file)
        {
            return $"The project has no file {ProjectStore.CodeFolder}/{reference.Name}.";
        }

        var others = CodeBlock.Read(file, _editor.Session.Schematic.Code)?.Files ?? [file];
        OpenCode(others, reference);
        return null;
    }

    private void OpenCode(ImmutableArray<CodeFile> files, ComponentRef? reference)
    {
        Close();
        _reference = reference;
        _original = reference is { } known ? _editor.Catalog.Find(known.ToString()) : null;
        _kept = null;
        _compiled = [];
        _code = _codeBefore = files;
        _changedOutside = false;
        _isShowing = true;
        IsCode = true;
        IsVerilogA = false;
        IsNew = reference is null;
        CanRename = IsNew;
        Title = IsNew ? "New part" : $"Edit {reference!.Value.Name}";
        Name = reference?.Name ?? "";
        Description = "";
        FileNames = [.. files.Select(f => f.Name)];
        FileIndex = 0;
        Text = files[0].Text;
        CheckText = null;
        _isShowing = false;
        Members = [];
        Pins.Clear();
        Parameters.Clear();
        Preview = null;
        IsChanged = false;
        RefreshCode();
        IsOpen = true;
    }

    private bool IsVerilog => _reference is { } reference ? CodeBlock.IsVerilogName(reference.Name) : KindIndex == VerilogKind;

    private string CodeFileName => _reference?.Name ?? FileNameOf(Name.Trim());

    /// <summary>The name with the ending of the language, unless it has one.</summary>
    private string FileNameOf(string name) => CodeBlock.IsSourceName(name) && CodeBlock.IsVerilogName(name) == IsVerilog ? name : name + (IsVerilog ? ".v" : ".cpp");

    /// <summary>The source and all that it can include, with what has been changed here.</summary>
    private ImmutableList<CodeFile> AllCode()
    {
        ImmutableArray<CodeFile> own = [_code[0] with { Name = CodeFileName }, .. _code.Skip(1)];
        return [.. _editor.Session.Schematic.Code.Where(f => !own.Any(o => o.Name.Equals(f.Name, StringComparison.OrdinalIgnoreCase))), .. own];
    }

    private void RefreshCode()
    {
        var block = CodeBlock.Read(_code[0] with { Name = FileNameOf("block") }, []);
        if (_nameFollows && block is not null && block.Type != Name)
        {
            _isShowing = true;
            Name = block.Type;
            _isShowing = false;
        }

        var all = AllCode();
        _block = CodeBlock.Read(all.First(f => f.Name == CodeFileName), all);
        Kind = "Code block";
        if (_block is not null)
        {
            _isShowing = true;
            Description = _block.Description;
            var (definition, _) = CodeBlockParts.Define(_block);
            Pins.Clear();
            foreach (var pin in _block.Pins)
            {
                var name = pin.Width is { } width ? pin.Name + (pin.Range ?? $"[{width - 1}:0]") : pin.Name;
                var row = new PartPinRow(new PlacedPin(name, name), _ => { }, (_, _) => { }) { HasName = false };
                row.Show(row.Pin, pin.IsOutput ? "Output" : "Input", false, false);
                Pins.Add(row);
            }

            Parameters.Clear();
            foreach (var parameter in definition.Parameters.Take(_block.Parameters.Length))
            {
                Parameters.Add(new PartParameterRow(parameter, false, _ => { }));
            }

            OnPropertyChanged(nameof(HasParameters));
            var reference = new ComponentRef(ComponentRef.CodeSource, CodeFileName);
            PreviewCatalog = new BlockCatalog(_editor.Library, SchematicDocument.Empty with { Code = all });
            Preview = new Sheet(ObjectId.NewId(), "Preview").With(new ComponentInstance(ObjectId.NewId(), reference, "A1", GridPoint.Origin));
            _isShowing = false;
        }

        ShowCode();
    }

    private void ShowCode()
    {
        var problems = new List<PartProblem>();
        var name = Name.Trim();
        if (IsNew && (name.Length == 0 || name.StartsWith('.') || name.IndexOfAny([.. "<>:\"/\\|?*"]) >= 0 || name.Any(char.IsControl)))
        {
            problems.Add(new(name.Length == 0 ? "The block needs a name, which is also that of its file." : "The block is a file with this name, so it can't have any of < > : \" / \\ | ? *", true));
        }
        else if (IsNew && (_editor.Session.Schematic.Code.Exists(f => f.Name.Equals(CodeFileName, StringComparison.OrdinalIgnoreCase)) || CodeFileName.Equals(CodeBlock.EntryName, StringComparison.OrdinalIgnoreCase)))
        {
            problems.Add(new($"The project already has a file {CodeFileName}.", true));
        }

        if (_block is null)
        {
            problems.Add(new($"This is no block yet: it needs a {(IsVerilog ? "module" : "struct that derives from melange::Block")}.", true));
        }
        else
        {
            problems.AddRange(_block.Problems.Select(p => new PartProblem(p.Message, true, _code[0].Name, p.Line)));
        }

        if (_changedOutside)
        {
            problems.Add(new("Another program changed the file meanwhile. Saving here replaces that.", false));
        }

        if (_reference is { } reference && _original is { } before && _block is not null && CodeBlockParts.Define(_block).Definition is var now
            && !before.Pins.Select(p => (p.Name, p.Position)).SequenceEqual(now.Pins.Select(p => (p.Name, p.Position))) && ProjectParts.CountOf(_editor.Session.Schematic, reference) is > 0 and var count)
        {
            problems.Add(new($"{(count == 1 ? "1 of these is" : $"{count} of these are")} on the sheets. The pins are at other places now, so look at the wires there.", false));
        }

        CanSave = !problems.Exists(p => p.IsError);
        Problems = [.. problems.Concat(_compiled).Select(p => new PartProblemRow(p, GoTo))];
    }

    private async Task SaveCodeAsync()
    {
        if (_editor.Session.Folder is null && (SaveProject is not { } save || !await save().ConfigureAwait(true)))
        {
            return;
        }

        var session = _editor.Session;
        session.RereadCode();
        var isFirst = session.Schematic.Code.IsEmpty;
        ImmutableArray<CodeFile> own = [_code[0] with { Name = CodeFileName }, .. _code.Skip(1)];
        try
        {
            IsChanged = false;
            _codeBefore = _code = own;
            session.WriteCode([.. own.Where(f => !session.Schematic.Code.Contains(f))]);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            IsChanged = true;
            Problems = [new PartProblemRow(new PartProblem($"The file could not be written: {e.Message}", true), GoTo)];
            return;
        }

        if (isFirst)
        {
            TrustCode?.Invoke();
        }

        Close();
        Saved?.Invoke(this, new PartInfo(ComponentRef.CodeSource, own[0].Name, _block?.Description ?? "", ProjectParts.Category));
    }

    private async Task<(bool, CompilerBuild?)> CompileCodeAsync(CancellationToken cancellationToken)
    {
        if (CompileCode is not { } compile || _block is not { } block)
        {
            return (false, null);
        }

        // What is written in a project without code is the user's own.
        var isOwn = IsNew && _editor.Session.Schematic.Code.IsEmpty;
        if (!isOwn && (AgreeToCode is not { } agree || !await agree([.. block.Files.Select(f => f.Name)]).ConfigureAwait(true)))
        {
            return (false, null);
        }

        CheckText = "Compiling…";
        return (true, await compile(block, cancellationToken).ConfigureAwait(true));
    }

    /// <summary>Opens the source in the editor the user has for such files, instead of this one.</summary>
    [RelayCommand(CanExecute = nameof(CanOpenOutside))]
    private async Task OpenOutsideAsync()
    {
        if (_editor.Session.Folder is not { } folder || OpenFile is not { } open
            || (IsChanged && (ConfirmDiscard is not { } confirm || !await confirm().ConfigureAwait(true))))
        {
            return;
        }

        var path = ProjectStore.CodePath(folder, FileIndex >= 0 && FileIndex < _codeBefore.Length ? _codeBefore[FileIndex].Name : CodeFileName);
        Close();
        try
        {
            if (!IsVerilog)
            {
                ProjectStore.WriteCodeHeader(folder); // An example, or a project from a repository, may come without it.
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Only the help of the other editor needs it.
        }

        await open(path).ConfigureAwait(true);
    }

    /// <summary>Follows a change of the files by another program, unless something was changed here too.</summary>
    private void FollowCode()
    {
        if (!IsOpen || !IsCode || IsNew)
        {
            return;
        }

        var now = _editor.Session.Schematic.Code;
        if (_codeBefore.All(f => now.Contains(f)))
        {
            return;
        }

        if (!IsChanged && now.Exists(f => f.Name == _codeBefore[0].Name))
        {
            EditCode(_reference!.Value);
        }
        else
        {
            _changedOutside = true;
            ShowCode();
        }
    }
}
