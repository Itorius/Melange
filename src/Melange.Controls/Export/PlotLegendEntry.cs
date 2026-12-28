using Avalonia.Media;

namespace Melange.Controls.Export;

/// <summary>A line of a plot's legend: a trace, or a run of a sweep.</summary>
public sealed record PlotLegendEntry(string Text, Color Color, bool Dashed = false);
