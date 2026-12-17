using System.Collections;

namespace Melange.Core.Diagnostics;

/// <summary>Collects diagnostics during an operation such as ERC or netlisting. Not thread-safe.</summary>
public sealed class DiagnosticCollector : IReadOnlyList<Diagnostic>
{
    private readonly List<Diagnostic> _items = [];

    public int Count => _items.Count;

    public Diagnostic this[int index] => _items[index];

    public bool HasErrors => _items.Exists(d => d.IsError);

    public int ErrorCount => _items.Count(d => d.IsError);

    public void Add(Diagnostic diagnostic)
    {
        ArgumentNullException.ThrowIfNull(diagnostic);
        _items.Add(diagnostic);
    }

    public void AddRange(IEnumerable<Diagnostic> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        foreach (var diagnostic in diagnostics)
        {
            Add(diagnostic);
        }
    }

    public void Error(string code, string message) => Add(Diagnostic.Error(code, message));

    public void Warning(string code, string message) => Add(Diagnostic.Warning(code, message));

    public void Info(string code, string message) => Add(Diagnostic.Info(code, message));

    /// <summary>A copy of the diagnostics collected so far, in the order they were added.</summary>
    public IReadOnlyList<Diagnostic> ToList() => [.. _items];

    public IEnumerator<Diagnostic> GetEnumerator() => _items.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
