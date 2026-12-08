using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using System.Windows.Documents;
using MBlock = Markdig.Syntax.Block;
using WBlock = System.Windows.Documents.Block;

namespace TBDVoice.RoleStudio.Controls;

public static class MarkdownPreview
{
    public static FlowDocument Render(string text)
    {
        var document = new FlowDocument
        {
            FontFamily = new FontFamily("Microsoft YaHei UI"), FontSize = 14, LineHeight = 25, PagePadding = new Thickness(28, 20, 28, 30),
            Foreground = new SolidColorBrush(Color.FromRgb(49, 46, 61)), Background = Brushes.White
        };
        foreach (var block in Markdown.Parse(text)) document.Blocks.Add(RenderBlock(block));
        return document;
    }
    private static WBlock RenderBlock(MBlock block)
    {
        switch (block)
        {
            case HeadingBlock heading:
                var title = Paragraph(heading.Inline); title.FontSize = heading.Level switch { 1 => 26, 2 => 21, _ => 17 };
                title.FontWeight = FontWeights.SemiBold; title.Margin = new Thickness(0, 18, 0, 12); return title;
            case ParagraphBlock paragraph: return Paragraph(paragraph.Inline);
            case ListBlock items:
                var list = new System.Windows.Documents.List { MarkerStyle = items.IsOrdered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc, Margin = new Thickness(8, 2, 0, 12), Padding = new Thickness(18, 0, 0, 0) };
                foreach (ListItemBlock item in items)
                {
                    var child = new ListItem(); foreach (var inner in item) child.Blocks.Add(RenderBlock(inner)); list.ListItems.Add(child);
                }
                return list;
            case QuoteBlock quote:
                var section = new Section { BorderBrush = new SolidColorBrush(Color.FromRgb(179, 166, 202)), BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(14, 4, 0, 0), Margin = new Thickness(0, 8, 0, 16) };
                foreach (var inner in quote) section.Blocks.Add(RenderBlock(inner)); return section;
            case CodeBlock code:
                return new Paragraph(new Run(code.Lines.ToString())) { FontFamily = new FontFamily("Consolas"), FontSize = 13, Background = new SolidColorBrush(Color.FromRgb(245, 244, 248)), Padding = new Thickness(12), Margin = new Thickness(0, 6, 0, 16) };
            case ThematicBreakBlock: return new Paragraph { BorderThickness = new Thickness(0, 1, 0, 0), BorderBrush = new SolidColorBrush(Color.FromRgb(224, 223, 230)), Margin = new Thickness(0, 12, 0, 12), FontSize = 1 };
            case HtmlBlock html:
                return new Paragraph(new Run(html.Lines.ToString())) { FontFamily = new FontFamily("Consolas"), FontSize = 12 };
            default: return new Paragraph();
        }
    }
    private static Paragraph Paragraph(ContainerInline? source)
    {
        var paragraph = new Paragraph { Margin = new Thickness(0, 0, 0, 12) };
        if (source is not null) AddInlines(paragraph.Inlines, source); return paragraph;
    }
    private static void AddInlines(InlineCollection target, ContainerInline source)
    {
        foreach (var inline in source)
        {
            switch (inline)
            {
                case LiteralInline literal: target.Add(new Run(literal.Content.ToString())); break;
                case CodeInline code: target.Add(new Run(code.Content) { FontFamily = new FontFamily("Consolas"), Background = new SolidColorBrush(Color.FromRgb(241, 239, 246)) }); break;
                case LineBreakInline line: target.Add(line.IsHard ? new LineBreak() : new Run(" ")); break;
                case EmphasisInline emphasis:
                    var span = new Span();
                    if (emphasis.DelimiterCount >= 2) span.FontWeight = FontWeights.Bold; else span.FontStyle = FontStyles.Italic;
                    AddInlines(span.Inlines, emphasis); target.Add(span); break;
                case LinkInline link:
                    // Preview is a native document: no HTML execution, remote images, or automatic navigation.
                    var label = new Span { Foreground = new SolidColorBrush(Color.FromRgb(98, 84, 139)) };
                    if (link.IsImage) label.Inlines.Add(new Run("图片："));
                    AddInlines(label.Inlines, link); target.Add(label); break;
                case ContainerInline container: AddInlines(target, container); break;
            }
        }
    }
}
