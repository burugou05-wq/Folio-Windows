using Folio.Core.Helpers;
using Xunit;

namespace Folio.Tests;

public sealed class SuggestionHelperTests
{
    [Fact]
    public void FilterSuggestions_ReturnsTopUnusedWhenQueryEmpty()
    {
        var candidates = new[] { "tag1", "tag2", "tag3", "tag4", "tag5", "tag6", "tag7", "tag8", "tag9", "tag10" };
        var result = SuggestionHelper.FilterSuggestions(candidates, query: "", exclude: ["tag2", "tag4"], maxCount: 8);

        Assert.Equal(["tag1", "tag3", "tag5", "tag6", "tag7", "tag8", "tag9", "tag10"], result);
    }

    [Fact]
    public void FilterSuggestions_FindsMatchesBeyondTopEightAndPrioritizesPrefix()
    {
        var candidates = new[]
        {
            "風景", "背景", "女の子", "オリジナル", "創作", "夏", "海", "青",
            "星降る夜", "青い夜空", "夜明け", "深夜"
        };

        var result = SuggestionHelper.FilterSuggestions(candidates, query: "夜", maxCount: 8);

        Assert.Equal(["夜明け", "星降る夜", "青い夜空", "深夜"], result);
    }

    [Fact]
    public void ExtractAndStripActiveQuery_HandlesCommaDelimiters()
    {
        Assert.Equal("miku", SuggestionHelper.ExtractActiveQuery("rin, miku"));
        Assert.Equal("len", SuggestionHelper.ExtractActiveQuery("rin、len"));
        Assert.Equal("", SuggestionHelper.ExtractActiveQuery("rin, "));

        Assert.Equal("rin, ", SuggestionHelper.StripActiveQuery("rin, miku"));
        Assert.Equal("", SuggestionHelper.StripActiveQuery("miku"));
    }
}
