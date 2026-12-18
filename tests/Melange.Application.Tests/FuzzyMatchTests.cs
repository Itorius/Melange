using Melange.Application.Commands;

namespace Melange.Application.Tests;

public sealed class FuzzyMatchTests
{
    [Theory]
    [InlineData("open", "Open results…")]
    [InlineData("or", "Open results…")]
    [InlineData("zf", "Zoom to fit")]
    [InlineData("ZOOM", "Zoom to fit")]
    [InlineData("log x", "Logarithmic x axis")]
    [InlineData("", "Anything")]
    public void Matches_characters_in_order(string query, string text) => Assert.NotNull(FuzzyMatch.Score(query, text));

    [Theory]
    [InlineData("xo", "Open results…")]
    [InlineData("zoomz", "Zoom to fit")]
    [InlineData("q", "Zoom to fit")]
    public void Rejects_what_is_not_there(string query, string text) => Assert.Null(FuzzyMatch.Score(query, text));

    [Theory]
    [InlineData("zf", "Zoom to fit", "Show frame time")]
    [InlineData("cur", "Measurement cursors", "Show frame time")]
    [InlineData("open", "Open results…", "Reopen something")]
    [InlineData("fr", "Show frame time", "Logarithmic x axis for real")]
    public void Ranks_word_starts_and_runs_higher(string query, string better, string worse)
    {
        var a = FuzzyMatch.Score(query, better);
        var b = FuzzyMatch.Score(query, worse);
        Assert.NotNull(a);
        Assert.True(b is null || a > b, $"{better} ({a}) should beat {worse} ({b}).");
    }
}
