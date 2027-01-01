using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Melange.Library.VerilogA;

/// <summary>One file of a model's source.</summary>
/// <param name="Name">Its path as the other files include it, with <c>/</c> between folders and never outside of the model's own folder.</param>
/// <param name="Text">Its text.</param>
public sealed record VerilogAFile(string Name, string Text);

/// <summary>
/// The device model of a part that is written in Verilog-A (docs/architecture/05-simulators.md, "Verilog-A models"): its source, which has to
/// be compiled before a run, or a file that is compiled already. Either way a run loads native code.
/// </summary>
public sealed partial record VerilogAModel
{
    private VerilogAModel(string module, ImmutableArray<VerilogAFile> files, string? compiledPath, string hash)
    {
        Module = IsName(module) ? module : throw new ArgumentException($"'{module}' is not the name of a module.", nameof(module));
        Files = files;
        CompiledPath = compiledPath;
        Hash = hash;
    }

    /// <summary>The module that is the part.</summary>
    public string Module { get; }

    /// <summary>The source, the file to compile first and then those it includes; empty for a compiled model.</summary>
    public ImmutableArray<VerilogAFile> Files { get; }

    /// <summary>The <c>.osdi</c> file of a model that came compiled; null for one with its source.</summary>
    public string? CompiledPath { get; }

    /// <summary>The SHA-256 of the source or of the compiled file, in hex: what the user agrees to run.</summary>
    public string Hash { get; }

    /// <summary>The parameters each part has of its own; the others belong to the model, and a <c>.model</c> line gives them.</summary>
    public ImmutableHashSet<string> InstanceParameters
    {
        get;
        init => field = value.WithComparer(StringComparer.OrdinalIgnoreCase);
    } = [];

    /// <summary>Whether it came with a project, so that the user has to agree before it is built or loaded. False for the user's own model files.</summary>
    public bool IsFromProject { get; init; }

    /// <summary>Reads the model again from where it came; null when it is no longer there. Null for one that can't change.</summary>
    public Func<VerilogAModel?>? Reload { get; init; }

    /// <summary>The module's name in a netlist. ngspice would take one that is called like a model or device of its own for that, so it gets another.</summary>
    public string NetlistName => NetlistNameOf(Module);

    /// <summary>The model as it is now, as the user may be writing it.</summary>
    public VerilogAModel Current() => Reload?.Invoke() is { } now ? now with { InstanceParameters = InstanceParameters, Reload = Reload } : this;

    /// <summary><see cref="NetlistName"/> of a module.</summary>
    public static string NetlistNameOf(string module) => SimulatorNames.IsTaken(module) ? "melange_" + module : module;

    /// <summary>The source to compile: as written, but with the modules called <see cref="NetlistNameOf"/>. Every line stays where it is.</summary>
    public ImmutableArray<VerilogAFile> FilesToCompile() =>
        [.. Files.Select(f => f with { Text = ModuleLine().Replace(f.Text, m => m.Groups[2].Success ? m.Groups[1].Value + NetlistNameOf(m.Groups[2].Value) : m.Value) })];

    /// <summary>A model with its source.</summary>
    public static VerilogAModel FromSource(string module, ImmutableArray<VerilogAFile> files)
    {
        if (files.IsDefaultOrEmpty)
        {
            throw new ArgumentException("A model needs its source.", nameof(files));
        }

        if (files.FirstOrDefault(f => !IsFileName(f.Name)) is { } wrong)
        {
            throw new ArgumentException($"'{wrong.Name}' is not the name of a source file.", nameof(files));
        }

        if (files.DistinctBy(f => f.Name, StringComparer.OrdinalIgnoreCase).Count() != files.Length)
        {
            throw new ArgumentException("Two source files have the same name.", nameof(files));
        }

        return new VerilogAModel(module, files, null, HashOf(files));
    }

    /// <summary>A model that is compiled already.</summary>
    /// <param name="module">The module.</param>
    /// <param name="path">The full path of the <c>.osdi</c> file.</param>
    /// <param name="hash">The file's SHA-256 in hex.</param>
    public static VerilogAModel FromCompiled(string module, string path, string hash)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(hash);
        return new VerilogAModel(module, [], path, hash);
    }

    /// <summary>Whether a text can be the name of a module or a parameter here: a plain identifier.</summary>
    public static bool IsName(string? text) => text is not null && Name().IsMatch(text);

    /// <summary>Whether a name is a path inside the model's folder that every system can have.</summary>
    public static bool IsFileName(string? name) =>
        name is { Length: > 0 and <= 200 } && name.Split('/').All(p => FilePart().IsMatch(p) && !p.EndsWith('.') && !p.EndsWith(' ') && !DeviceName().IsMatch(p));

    private static string HashOf(ImmutableArray<VerilogAFile> files)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var file in files)
        {
            // With their lengths, so that text cannot move from one file to the next. Line ends are the same in git on every system.
            foreach (var bytes in new[] { file.Name, file.Text.ReplaceLineEndings("\n") }.Select(Encoding.UTF8.GetBytes))
            {
                hash.AppendData(BitConverter.GetBytes((long)bytes.Length));
                hash.AppendData(bytes);
            }
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    [GeneratedRegex(@"\A[A-Za-z_][A-Za-z0-9_]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex Name();

    // Comments and texts come first, so that the word in them is left alone.
    [GeneratedRegex(@"//[^\n]*|/\*(?s:.*?)\*/|""(?:[^""\\\n]|\\.)*""|\b((?:macro)?module\s+)([A-Za-z_][A-Za-z0-9_]*)", RegexOptions.CultureInvariant)]
    private static partial Regex ModuleLine();

    [GeneratedRegex(@"\A[^\x00-\x1f<>:""/\\|?*]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex FilePart();

    [GeneratedRegex(@"\A(con|prn|aux|nul|com\d|lpt\d)(\..*)?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DeviceName();
}
