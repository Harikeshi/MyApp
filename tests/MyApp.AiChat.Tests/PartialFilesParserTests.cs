using MyApp.AiChatApi.Services;

namespace MyApp.AiChat.Tests;

/// <summary>Разбор вызова create_files, в том числе оборванного по лимиту длины.</summary>
public class PartialFilesParserTests
{
    [Fact]
    public void Complete_json_returns_all_files()
    {
        var items = PartialFilesParser.Parse("""{"files":[{"path":"a.txt","content":"hi\n"},{"path":"src/b.cs","content":"x"}]}""");

        Assert.Collection(items,
            a => { Assert.Equal("a.txt", a.Path); Assert.Equal("hi\n", a.Content); Assert.True(a.Complete); Assert.False(a.Append); },
            b => { Assert.Equal("src/b.cs", b.Path); Assert.Equal("x", b.Content); Assert.True(b.Complete); });
    }

    [Fact]
    public void Cut_inside_content_keeps_the_text_that_arrived_and_marks_it_incomplete()
    {
        var items = PartialFilesParser.Parse("""{"files":[{"path":"a.txt","content":"one"},{"path":"b.txt","content":"par""");

        Assert.Equal(2, items.Count);
        Assert.True(items[0].Complete);
        Assert.Equal("b.txt", items[1].Path);
        Assert.Equal("par", items[1].Content);
        Assert.False(items[1].Complete);
    }

    [Fact]
    public void A_single_huge_file_is_not_lost_when_it_is_cut()
    {
        var items = PartialFilesParser.Parse("{\"files\":[{\"path\":\"big.cpp\",\"content\":\"line1\\nline2\\n\\\"quoted\\\" and more");

        var file = Assert.Single(items);
        Assert.Equal("big.cpp", file.Path);
        Assert.Equal("line1\nline2\n\"quoted\" and more", file.Content);
        Assert.False(file.Complete);
    }

    [Theory]
    [InlineData("""{"files":[{"path":"b.t""")]            // оборвалось внутри имени файла
    [InlineData("""{"files":[{"path":"b.txt","content":""")] // содержимого ещё нет
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("not json")]
    public void Nothing_usable_returns_no_files(string json) => Assert.Empty(PartialFilesParser.Parse(json));

    [Fact]
    public void Cut_in_the_middle_of_an_escape_drops_only_the_broken_escape()
    {
        Assert.Equal("a", Assert.Single(PartialFilesParser.Parse("""{"files":[{"path":"p","content":"a\""")).Content);
        Assert.Equal("a", Assert.Single(PartialFilesParser.Parse("""{"files":[{"path":"p","content":"a\u00""")).Content);
    }

    [Fact]
    public void Unicode_escapes_and_a_cut_surrogate_pair_are_handled()
    {
        var whole = Assert.Single(PartialFilesParser.Parse("""{"files":[{"path":"p","content":"\u0416\u0443\u043a"}]}"""));
        Assert.Equal("Жук", whole.Content);

        var cut = Assert.Single(PartialFilesParser.Parse("""{"files":[{"path":"p","content":"ok\ud83d"""));
        Assert.Equal("ok", cut.Content);   // половина эмодзи не остаётся в файле
    }

    [Fact]
    public void Append_flag_and_key_order_do_not_matter()
    {
        var item = Assert.Single(PartialFilesParser.Parse("""{"files":[{"append":true,"content":"tail","path":"a.txt"}]}"""));

        Assert.True(item.Append);
        Assert.Equal("a.txt", item.Path);
        Assert.Equal("tail", item.Content);
        Assert.True(item.Complete);
    }

    [Fact]
    public void Unknown_keys_are_skipped_and_path_text_inside_content_is_not_a_key()
    {
        var items = PartialFilesParser.Parse(
            """{"note":{"a":[1,2,"x\"y"]},"files":[{"path":"a","content":"\"path\": \"fake\"","extra":null},{"path":"b","content":"2"}]}""");

        Assert.Equal(new[] { "a", "b" }, items.Select(i => i.Path).ToArray());
        Assert.Equal("\"path\": \"fake\"", items[0].Content);
    }
}
