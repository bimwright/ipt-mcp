using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace Bimwright.Ipt.Shared.Reports;

public enum MarkdownBlockKind { Heading, Paragraph, Bullet, Numbered, Quote, Code, Rule, Table }

public enum MarkdownInlineKind { Text, Strong, Emphasis, Code }

public sealed record MarkdownInline(MarkdownInlineKind Kind, string Text);

/// <summary>
/// One block. <see cref="Level"/> is the heading level (1-6), the list indent (0-3) or the number of a numbered
/// item. <see cref="Code"/> holds a fenced block's text; <see cref="Rows"/> a table's cells (first row = header).
/// </summary>
public sealed class MarkdownBlock
{
    public MarkdownBlockKind Kind { get; init; }
    public int Level { get; init; }
    public IReadOnlyList<MarkdownInline> Inlines { get; init; } = Array.Empty<MarkdownInline>();
    public string? Code { get; init; }
    public IReadOnlyList<IReadOnlyList<IReadOnlyList<MarkdownInline>>> Rows { get; init; } =
        Array.Empty<IReadOnlyList<IReadOnlyList<MarkdownInline>>>();
}

/// <summary>
/// The Markdown subset of a report body: headings, paragraphs, bullet and numbered lists, quotes, fenced code,
/// <c>---</c> rules and pipe tables; inline <c>**bold**</c>, <c>*italic*</c> and <c>`code`</c>. Underscores are
/// literal (names like <c>Part_1</c> stay intact). A link keeps only its label: nothing in a report opens a URL.
/// Host-free and total: any text parses.
/// </summary>
public static class MarkdownLite
{
    private static readonly Regex Heading = new(@"^(#{1,6})\s+(.*?)\s*#*\s*$");
    private static readonly Regex Rule = new(@"^\s{0,3}([-*_])(\s*\1){2,}\s*$");
    private static readonly Regex Bullet = new(@"^(\s*)[-*+]\s+(.*)$");
    private static readonly Regex Numbered = new(@"^(\s*)(\d{1,9})[.)]\s+(.*)$");
    private static readonly Regex TableSeparator = new(@"^\s*\|?\s*:?-{1,}:?\s*(\|\s*:?-{1,}:?\s*)*\|?\s*$");

    public static IReadOnlyList<MarkdownBlock> Parse(string? text)
    {
        var blocks = new List<MarkdownBlock>();
        if (string.IsNullOrEmpty(text)) return blocks;
        var lines = text!.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var paragraph = new StringBuilder();

        void Flush()
        {
            if (paragraph.Length == 0) return;
            blocks.Add(new MarkdownBlock { Kind = MarkdownBlockKind.Paragraph, Inlines = ParseInline(paragraph.ToString()) });
            paragraph.Clear();
        }

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var trimmed = line.Trim();
            if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                Flush();
                var fence = trimmed.Substring(0, 3);
                var code = new StringBuilder();
                for (i++; i < lines.Length && !lines[i].Trim().StartsWith(fence, StringComparison.Ordinal); i++)
                    code.Append(code.Length == 0 ? "" : "\n").Append(lines[i]);
                blocks.Add(new MarkdownBlock { Kind = MarkdownBlockKind.Code, Code = code.ToString() });
                continue;
            }
            if (trimmed.Length == 0) { Flush(); continue; }
            Match m;
            if ((m = Heading.Match(trimmed)).Success)
            {
                Flush();
                blocks.Add(new MarkdownBlock { Kind = MarkdownBlockKind.Heading, Level = m.Groups[1].Length, Inlines = ParseInline(m.Groups[2].Value) });
                continue;
            }
            if (Rule.IsMatch(line))
            {
                Flush();
                blocks.Add(new MarkdownBlock { Kind = MarkdownBlockKind.Rule });
                continue;
            }
            if (trimmed.StartsWith("|", StringComparison.Ordinal) && i + 1 < lines.Length && TableSeparator.IsMatch(lines[i + 1])
                && lines[i + 1].Contains("-"))
            {
                Flush();
                var rows = new List<IReadOnlyList<IReadOnlyList<MarkdownInline>>> { Cells(trimmed) };
                for (i += 2; i < lines.Length && lines[i].Trim().StartsWith("|", StringComparison.Ordinal); i++)
                    rows.Add(Cells(lines[i].Trim()));
                i--;
                blocks.Add(new MarkdownBlock { Kind = MarkdownBlockKind.Table, Rows = rows });
                continue;
            }
            if ((m = Bullet.Match(line)).Success)
            {
                Flush();
                blocks.Add(new MarkdownBlock { Kind = MarkdownBlockKind.Bullet, Level = Indent(m.Groups[1].Value), Inlines = ParseInline(m.Groups[2].Value) });
                continue;
            }
            if ((m = Numbered.Match(line)).Success)
            {
                Flush();
                blocks.Add(new MarkdownBlock { Kind = MarkdownBlockKind.Numbered, Level = int.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture),
                    Inlines = ParseInline(m.Groups[3].Value) });
                continue;
            }
            if (trimmed.StartsWith(">", StringComparison.Ordinal))
            {
                Flush();
                blocks.Add(new MarkdownBlock { Kind = MarkdownBlockKind.Quote, Inlines = ParseInline(trimmed.Substring(1).TrimStart()) });
                continue;
            }
            paragraph.Append(paragraph.Length == 0 ? "" : " ").Append(trimmed);
        }
        Flush();
        return blocks;
    }

    /// <summary>Inline spans of one line. Unclosed markers stay literal text.</summary>
    public static IReadOnlyList<MarkdownInline> ParseInline(string text)
    {
        var result = new List<MarkdownInline>();
        var plain = new StringBuilder();
        void Add(MarkdownInlineKind kind, string value)
        {
            if (plain.Length > 0) { result.Add(new MarkdownInline(MarkdownInlineKind.Text, plain.ToString())); plain.Clear(); }
            if (value.Length > 0) result.Add(new MarkdownInline(kind, value));
        }

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\\' && i + 1 < text.Length && "\\`*_[]()#|-".IndexOf(text[i + 1]) >= 0)
            {
                plain.Append(text[++i]);
                continue;
            }
            if (c == '`' && text.IndexOf('`', i + 1) is var codeEnd && codeEnd > i + 1)
            {
                Add(MarkdownInlineKind.Code, text.Substring(i + 1, codeEnd - i - 1));
                i = codeEnd;
                continue;
            }
            if (c == '*' && i + 1 < text.Length && text[i + 1] == '*'
                && text.IndexOf("**", i + 2, StringComparison.Ordinal) is var strongEnd && strongEnd > i + 2)
            {
                Add(MarkdownInlineKind.Strong, text.Substring(i + 2, strongEnd - i - 2));
                i = strongEnd + 1;
                continue;
            }
            if (c == '*' && i + 1 < text.Length && text[i + 1] != ' ' && text[i + 1] != '*'
                && text.IndexOf('*', i + 1) is var emEnd && emEnd > i + 1 && text[emEnd - 1] != ' ')
            {
                Add(MarkdownInlineKind.Emphasis, text.Substring(i + 1, emEnd - i - 1));
                i = emEnd;
                continue;
            }
            if (c == '[' && text.IndexOf("](", i + 1, StringComparison.Ordinal) is var labelEnd && labelEnd > i
                && text.IndexOf(')', labelEnd + 2) is var linkEnd && linkEnd > labelEnd)
            {
                plain.Append(text, i + 1, labelEnd - i - 1);   // label only; a report never opens a URL
                i = linkEnd;
                continue;
            }
            plain.Append(c);
        }
        Add(MarkdownInlineKind.Text, "");
        return result;
    }

    /// <summary>Plain text of a body (headings, items and cells on their own lines), for copying.</summary>
    public static string ToPlainText(IReadOnlyList<MarkdownBlock> blocks)
    {
        var text = new StringBuilder();
        foreach (var block in blocks)
        {
            switch (block.Kind)
            {
                case MarkdownBlockKind.Code: text.AppendLine(block.Code); break;
                case MarkdownBlockKind.Rule: text.AppendLine("---"); break;
                case MarkdownBlockKind.Table:
                    foreach (var row in block.Rows)
                        text.AppendLine(string.Join(" | ", ConvertAll(row, cell => Join(cell))));
                    break;
                case MarkdownBlockKind.Bullet: text.Append(new string(' ', block.Level * 2)).Append("- ").AppendLine(Join(block.Inlines)); break;
                case MarkdownBlockKind.Numbered: text.Append(block.Level).Append(". ").AppendLine(Join(block.Inlines)); break;
                default: text.AppendLine(Join(block.Inlines)); break;
            }
        }
        return text.ToString().TrimEnd();
    }

    private static string Join(IReadOnlyList<MarkdownInline> inlines)
    {
        var text = new StringBuilder();
        foreach (var inline in inlines) text.Append(inline.Text);
        return text.ToString();
    }

    private static List<string> ConvertAll<T>(IReadOnlyList<T> items, Func<T, string> map)
    {
        var list = new List<string>(items.Count);
        foreach (var item in items) list.Add(map(item));
        return list;
    }

    private static int Indent(string whitespace)
    {
        var width = 0;
        foreach (var ch in whitespace) width += ch == '\t' ? 4 : 1;
        return Math.Min(3, width / 2);
    }

    private static IReadOnlyList<IReadOnlyList<MarkdownInline>> Cells(string row)
    {
        var inner = row.Trim();
        if (inner.StartsWith("|", StringComparison.Ordinal)) inner = inner.Substring(1);
        if (inner.EndsWith("|", StringComparison.Ordinal) && !inner.EndsWith("\\|", StringComparison.Ordinal)) inner = inner.Substring(0, inner.Length - 1);
        var cells = new List<IReadOnlyList<MarkdownInline>>();
        var cell = new StringBuilder();
        for (var i = 0; i < inner.Length; i++)
        {
            if (inner[i] == '\\' && i + 1 < inner.Length && inner[i + 1] == '|') { cell.Append('|'); i++; continue; }
            if (inner[i] == '|') { cells.Add(ParseInline(cell.ToString().Trim())); cell.Clear(); continue; }
            cell.Append(inner[i]);
        }
        cells.Add(ParseInline(cell.ToString().Trim()));
        return cells;
    }
}
