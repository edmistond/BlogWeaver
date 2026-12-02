using BlogWeaver.Posts;

namespace BlogWeaver.Tests;

public class FootnotesTests
{
    private static string Renumber(string text) => Footnotes.Renumber(text).Text;

    [Fact]
    public void Numbers_by_first_reference_and_sorts_the_footnote_text()
    {
        var result = Footnotes.Renumber("""
            First[^7] and second[^2] and third[^15].

            [^2]: Two.
            [^15]: Fifteen.
            [^7]: Seven.

            """);

        Assert.Equal("""
            First[^1] and second[^2] and third[^3].

            [^1]: Seven.
            [^2]: Two.
            [^3]: Fifteen.

            """, result.Text);
        Assert.Equal(3, result.Count);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void Swapped_numbers_do_not_collide()
    {
        Assert.Equal("""
            A[^1] B[^2] C[^3]

            [^1]: was two
            [^2]: was one
            [^3]: was three
            """, Renumber("""
            A[^2] B[^1] C[^3]

            [^1]: was one
            [^2]: was two
            [^3]: was three
            """));
    }

    [Fact]
    public void Text_already_in_order_is_returned_unchanged()
    {
        const string text = "One[^1] two[^2].\n\n[^1]: First.\n\n[^2]: Second.\n";
        Assert.Equal(text, Renumber(text));
    }

    [Fact]
    public void Text_without_footnotes_is_returned_unchanged()
    {
        const string text = "Nothing here.\r\n\r\n\r\nReally.";
        var result = Footnotes.Renumber(text);
        Assert.Equal(text, result.Text);
        Assert.Equal(0, result.Count);
    }

    [Fact]
    public void Named_labels_become_numbers_and_repeats_share_one()
    {
        Assert.Equal("""
            A[^1] B[^2] A again[^1].

            [^1]: The note.
            [^2]: Three.
            """, Renumber("""
            A[^note] B[^3] A again[^Note].

            [^3]: Three.
            [^note]: The note.
            """));
    }

    [Fact]
    public void Code_is_left_alone()
    {
        const string text = """
            Real[^1], but `not[^9]` and ``also `not`[^9]``.

            ```md
            Example[^9]

            [^9]: Example text.
            ```

            [^1]: Real, with `[^9]` in it.
            """;
        Assert.Equal(text, Renumber(text));
    }

    [Fact]
    public void Escaped_references_are_left_alone()
    {
        const string text = "Real[^1] and literal \\[^9].\n\n[^1]: Real.";
        Assert.Equal(text, Renumber(text));
    }

    [Fact]
    public void Multi_paragraph_and_hard_wrapped_footnotes_move_whole()
    {
        Assert.Equal("""
            A[^1] B[^2]

            [^1]: Wrapped
            onto a second line.

            [^2]: First paragraph.

                Second paragraph.

                ```
                code[^2]
                ```
            """, Renumber("""
            A[^b] B[^a]

            [^a]: First paragraph.

                Second paragraph.

                ```
                code[^2]
                ```

            [^b]: Wrapped
            onto a second line.
            """));
    }

    [Fact]
    public void Footnotes_in_the_middle_move_to_the_end()
    {
        Assert.Equal("""
            One[^1].

            Two[^2].

            ## After

            [^1]: First.

            [^2]: Second.

            """, Renumber("""
            One[^1].

            [^1]: First.

            Two[^2].

            [^2]: Second.

            ## After

            """));
    }

    [Fact]
    public void Footnotes_on_consecutive_lines_stay_that_way()
    {
        Assert.Equal("A[^1] B[^2]\n\n[^1]: a\n[^2]: b", Renumber("A[^x] B[^y]\n\n[^y]: b\n[^x]: a"));
    }

    [Fact]
    public void A_reference_inside_a_footnote_is_numbered_after_the_body()
    {
        Assert.Equal("""
            A[^1] B[^2]

            [^1]: See also[^3].

            [^2]: B.

            [^3]: Nested.
            """, Renumber("""
            A[^a] B[^b]

            [^n]: Nested.

            [^a]: See also[^n].

            [^b]: B.
            """));
    }

    [Fact]
    public void Missing_unused_and_repeated_footnotes_are_kept_and_reported()
    {
        var result = Footnotes.Renumber("""
            A[^5] B[^2]

            [^2]: Two.
            [^9]: Never used.
            [^2]: Two again.
            """);

        Assert.Equal("""
            A[^1] B[^2]

            [^2]: Two.
            [^2]: Two again.
            [^3]: Never used.
            """, result.Text);
        Assert.Equal(
            [
                "[^1] (was [^5]) has no footnote text.",
                "Footnote 2 is written more than once.",
                "Footnote 3 (was [^9]) is never referenced.",
            ],
            result.Warnings);
    }

    [Fact]
    public void Windows_line_endings_are_kept()
    {
        Assert.Equal("A[^1] B[^2]\r\n\r\n[^1]: a\r\n\r\n[^2]: b\r\n", Renumber("A[^2] B[^1]\r\n\r\n[^1]: b\r\n\r\n[^2]: a\r\n"));
    }

    [Fact]
    public void Running_it_twice_changes_nothing_more()
    {
        var once = Renumber("B[^b] A[^a]\n\n[^a]: a\n\nMiddle[^c].\n\n[^c]: c\n[^b]: b\n");
        Assert.Equal(once, Renumber(once));
    }
}
