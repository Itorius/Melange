namespace Melange.Core.Diagnostics;

public enum DiagnosticSeverity
{
    Info,
    Warning,
    Error,
}

/// <summary>
/// A position in a text: a file (if any), a 1-based line and column, and the length of the
/// span it covers (0 when it marks a single position).
/// </summary>
public readonly record struct SourceLocation(string? File, int Line, int Column, int Length = 0)
{
    /// <summary>A span within a single-line text such as a parameter value; <paramref name="index"/> is 0-based.</summary>
    public static SourceLocation InLine(int index, int length) => new(null, 1, index + 1, length);

    public override string ToString() => File is null ? $"{Line}:{Column}" : $"{File}({Line},{Column})";
}

/// <summary>
/// Something worth telling the user about: an ERC finding, a netlisting problem, a simulator
/// error, an invalid value. <see cref="Code"/> is stable and meant for tools and agents;
/// <see cref="Message"/> is for people. A diagnostic can point at document objects, at a
/// location in a text, or both.
/// </summary>
public sealed record Diagnostic(DiagnosticSeverity Severity, string Code, string Message)
{
    public IReadOnlyList<ObjectId> Objects { get; init; } = [];

    public SourceLocation? Location { get; init; }

    public bool IsError => Severity == DiagnosticSeverity.Error;

    public static Diagnostic Error(string code, string message) => new(DiagnosticSeverity.Error, code, message);

    public static Diagnostic Warning(string code, string message) => new(DiagnosticSeverity.Warning, code, message);

    public static Diagnostic Info(string code, string message) => new(DiagnosticSeverity.Info, code, message);

    public Diagnostic At(SourceLocation location) => this with { Location = location };

    public Diagnostic For(params IReadOnlyList<ObjectId> objects) => this with { Objects = objects };

    public override string ToString()
    {
        var where = Location is { } location ? $"{location}: " : string.Empty;
        return $"{where}{Severity.ToString().ToLowerInvariant()} {Code}: {Message}";
    }
}
