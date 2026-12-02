using BlogWeaver.Posts;

namespace BlogWeaver.Tests;

public class PostFileTests
{
    private const string Sample = """
        ---
        title: "Apple's Live Captions, Revisited"
        date: 2025-03-04
        summary: "A second look."
        tags: [captions, post, apple]
        draft: false
        ---

        Body text here.
        <!-- more -->

        ## Heading

        """;

    private static string Roundtrip(string text, Func<PostFields, PostFields>? change = null)
    {
        var p = PostFile.Parse(text);
        return PostFile.Render(change?.Invoke(p.Fields) ?? p.Fields, p.RawFrontmatter, p.BodySeparator, p.Body, p.NewLine);
    }

    [Fact]
    public void Parses_known_fields()
    {
        var p = PostFile.Parse(Sample);
        Assert.Equal("Apple's Live Captions, Revisited", p.Fields.Title);
        Assert.Equal("2025-03-04", p.Fields.Date);
        Assert.Equal("A second look.", p.Fields.Summary);
        Assert.Equal(["captions", "post", "apple"], p.Fields.Tags);
        Assert.Null(p.Fields.Permalink);
        Assert.StartsWith("Body text here.", p.Body);
        Assert.Equal("\n", p.BodySeparator);
    }

    [Fact]
    public void Untouched_post_round_trips_exactly() => Assert.Equal(Sample, Roundtrip(Sample));

    [Theory]
    [InlineData("---\ntitle: Plain title\ndate: 2021-01-02T10:00:00-05:00\ntags:\n  - one\n  - two\n---\nNo blank line.\n")]
    [InlineData("---\ntitle: 'Single quoted'\nsummary: >\n  Folded\n  text\n# a comment\ncustom:\n  nested: 1\n---\n\n\nTwo blank lines.\n")]
    [InlineData("---\r\ntitle: \"Windows\"\r\ndate: 2024-01-01\r\n---\r\n\r\nCRLF body.\r\n")]
    [InlineData("---\ntitle: \"Empty summary\"\nsummary: \"\"\ntags: [post]\n---\n\nBody\n")]
    public void Assorted_styles_round_trip_exactly(string text) => Assert.Equal(text, Roundtrip(text));

    [Fact]
    public void Changing_one_field_rewrites_only_that_line()
    {
        var result = Roundtrip(Sample, f => f with { Tags = ["captions", "post", "apple", "macos 26"] });
        Assert.Equal(Sample.Replace("tags: [captions, post, apple]", "tags: [captions, post, apple, \"macos 26\"]"), result);
    }

    [Fact]
    public void New_fields_are_appended_and_cleared_fields_removed()
    {
        var result = Roundtrip(Sample, f => f with { Summary = null, Permalink = "/captions/apple" });
        Assert.DoesNotContain("summary:", result);
        Assert.Contains("draft: false\npermalink: /captions/apple\n---\n", result);
    }

    [Fact]
    public void New_draft_renders_like_the_new_post_script()
    {
        var fields = new PostFields("It's \"quoted\" — naïve", "2026-12-02T09:30:00-05:00", null, ["post"], null);
        var text = PostFile.Render(fields, "", "\n", "Hello\n");
        Assert.Equal("---\ntitle: \"It's \\\"quoted\\\" — naïve\"\ndate: 2026-12-02T09:30:00-05:00\ntags: [post]\n---\n\nHello\n", text);
        Assert.Equal(fields.Title, PostFile.Parse(text).Fields.Title);
    }

    [Fact]
    public void File_without_frontmatter_is_all_body()
    {
        var p = PostFile.Parse("Just text\n---\nmore\n");
        Assert.Equal("", p.RawFrontmatter);
        Assert.Equal("Just text\n---\nmore\n", p.Body);
    }

    [Theory]
    [InlineData("My Post Title", "my-post-title")]
    [InlineData("Apple’s Café: It's 100% “Déjà Vu”!", "apples-cafe-its-100-deja-vu")]
    public void Slug_matches_new_post_script(string title, string slug) => Assert.Equal(slug, Slug.From(title));

    [Fact]
    public void Diff_marks_added_and_removed_lines()
    {
        var diff = LineDiff.Compute("a\nb\nc", "a\nc\nd");
        Assert.Equal([DiffKind.Same, DiffKind.Removed, DiffKind.Same, DiffKind.Added], diff.Select(d => d.Kind));
    }

    /// <summary>Checks every post in a real blog checkout. Runs only when BLOGWEAVER_TEST_POSTS points at one.</summary>
    [Fact]
    public void Every_post_in_the_blog_round_trips_exactly()
    {
        var dir = Environment.GetEnvironmentVariable("BLOGWEAVER_TEST_POSTS");
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;

        var failures = Directory.EnumerateFiles(dir, "*.md", SearchOption.AllDirectories)
            .Where(f => { var t = File.ReadAllText(f); return Roundtrip(t) != t; })
            .ToList();
        Assert.Empty(failures);
    }
}
