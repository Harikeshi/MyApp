using MyApp.Application.Search;

namespace MyApp.Tests.Application;

public class SnippetTests
{
    [Fact]
    public void Short_text_is_returned_whole()
    {
        Assert.Equal("купить молоко", Snippet.Around("купить молоко", "молоко"));
    }

    [Fact]
    public void Long_text_is_cut_around_the_first_match_case_insensitively()
    {
        var text = new string('a', 200) + " Needle " + new string('b', 200);

        var snippet = Snippet.Around(text, "needle");

        Assert.Contains("Needle", snippet);
        Assert.StartsWith("…", snippet);
        Assert.EndsWith("…", snippet);
        Assert.InRange(snippet.Length, 100, 200);
    }

    [Fact]
    public void Without_a_match_the_beginning_is_returned()
    {
        var snippet = Snippet.Around(new string('x', 500), "zzz");

        Assert.EndsWith("…", snippet);
        Assert.False(snippet.StartsWith("…"));
    }
}
