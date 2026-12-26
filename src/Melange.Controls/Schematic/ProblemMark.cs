namespace Melange.Controls.Schematic;

/// <summary>The problems of one part, badged on the canvas.</summary>
/// <param name="IsError">Whether one of them is an error; otherwise all are warnings.</param>
/// <param name="Messages">What they are, errors first.</param>
public sealed record ProblemMark(bool IsError, IReadOnlyList<string> Messages);
