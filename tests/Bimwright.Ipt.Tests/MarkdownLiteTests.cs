using Bimwright.Ipt.Shared.Reports;

namespace Bimwright.Ipt.Tests;

/// <summary>The Markdown subset a report body is shown with in the Reports window.</summary>
public sealed class MarkdownLiteTests
{
    [Fact]
    public void Blocks_cover_headings_lists_quotes_code_rules_and_tables()
    {
        var blocks = MarkdownLite.Parse(string.Join("\r\n",
            "## Changed", "First line", "continues here.", "",
            "- Flange 8 mm", "  - nested", "2. Second step", "> Check the hole",
            "```", "Ipt.Doc(\"A\")", "  indented", "```", "---",
            "| Part | Mass |", "|---|--:|", "| Bracket | 1.2 kg |", "| Pipe \\| tube | 3 |"));
        Assert.Equal(new[]
        {
            MarkdownBlockKind.Heading, MarkdownBlockKind.Paragraph, MarkdownBlockKind.Bullet, MarkdownBlockKind.Bullet,
            MarkdownBlockKind.Numbered, MarkdownBlockKind.Quote, MarkdownBlockKind.Code, MarkdownBlockKind.Rule, MarkdownBlockKind.Table,
        }, blocks.Select(b => b.Kind));
        Assert.Equal(2, blocks[0].Level);
        Assert.Equal("First line continues here.", blocks[1].Inlines.Single().Text);
        Assert.Equal((0, 1), (blocks[2].Level, blocks[3].Level));
        Assert.Equal(2, blocks[4].Level);
        Assert.Equal("Ipt.Doc(\"A\")\n  indented", blocks[6].Code);
        var table = blocks[8].Rows;
        Assert.Equal(3, table.Count);
        Assert.Equal("Mass", table[0][1].Single().Text);
        Assert.Equal("Pipe | tube", table[2][0].Single().Text);
    }

    [Fact]
    public void Inline_bold_italic_and_code_and_underscores_stay_literal()
    {
        var inlines = MarkdownLite.ParseInline("Set **Part_1** to *8 mm* with `Ipt.Set()` and snake_case_name");
        Assert.Equal(new[]
        {
            (MarkdownInlineKind.Text, "Set "), (MarkdownInlineKind.Strong, "Part_1"), (MarkdownInlineKind.Text, " to "),
            (MarkdownInlineKind.Emphasis, "8 mm"), (MarkdownInlineKind.Text, " with "), (MarkdownInlineKind.Code, "Ipt.Set()"),
            (MarkdownInlineKind.Text, " and snake_case_name"),
        }, inlines.Select(i => (i.Kind, i.Text)));
    }

    [Fact]
    public void A_link_keeps_only_its_label_and_unclosed_markers_stay_text()
    {
        Assert.Equal("see the drawing", string.Concat(MarkdownLite.ParseInline("see [the drawing](https://example.invalid/x)").Select(i => i.Text)));
        var odd = MarkdownLite.ParseInline("2 * 3 and **open and `tick");
        Assert.All(odd, i => Assert.Equal(MarkdownInlineKind.Text, i.Kind));
        Assert.Equal("2 * 3 and **open and `tick", string.Concat(odd.Select(i => i.Text)));
    }

    [Fact]
    public void Empty_and_unclosed_fences_parse_and_plain_text_keeps_the_structure()
    {
        Assert.Empty(MarkdownLite.Parse(null));
        Assert.Empty(MarkdownLite.Parse("  \n\n"));
        var unclosed = MarkdownLite.Parse("```\ncode to the end");
        Assert.Equal("code to the end", Assert.Single(unclosed).Code);
        Assert.Equal("Changed\n- Flange\n1. Step", MarkdownLite.ToPlainText(MarkdownLite.Parse("# Changed\n- Flange\n1. Step")).Replace("\r\n", "\n"));
    }
}
