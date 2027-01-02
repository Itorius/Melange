namespace Melange.Core;

/// <summary>A source file for code blocks, which is a plain file of the project's folder (docs/architecture/03-schematic-model.md, "Code blocks").</summary>
/// <param name="Name">Its path in <c>library/code</c>, with <c>/</c> between folders.</param>
/// <param name="Text">Its text.</param>
public sealed record CodeFile(string Name, string Text);
