using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Highlighting.Xshd;
using ICSharpCode.AvalonEdit.Search;
using System.Xml;

namespace TBDVoice.RoleStudio.Controls;

public sealed class CodeEditor : UserControl
{
    public TextEditor Editor { get; } = new()
    {
        ShowLineNumbers = true, FontFamily = new FontFamily("Cascadia Mono, Consolas, Microsoft YaHei UI"), FontSize = 14,
        Background = Brushes.White, Foreground = new SolidColorBrush(Color.FromRgb(51, 49, 65)), Padding = new Thickness(8, 14, 12, 14),
        VerticalScrollBarVisibility = ScrollBarVisibility.Visible, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        LineNumbersForeground = new SolidColorBrush(Color.FromRgb(145, 140, 157))
    };
    public CodeEditor(bool json)
    {
        Editor.Options.IndentationSize = 2; Editor.Options.ConvertTabsToSpaces = true;
        Editor.Options.HighlightCurrentLine = true; Editor.Options.EnableHyperlinks = false; Editor.Options.EnableEmailHyperlinks = false;
        Editor.TextArea.TextView.CurrentLineBackground = new SolidColorBrush(Color.FromRgb(247, 245, 250));
        Editor.TextArea.TextView.CurrentLineBorder = new Pen(Brushes.Transparent, 0);
        Editor.WordWrap = !json;
        Editor.SyntaxHighlighting = Load(json ? JsonHighlighting : MarkdownHighlighting);
        SearchPanel.Install(Editor);
        Content = Editor;
    }
    public string Text { get => Editor.Text; set => Editor.Text = value; }
    private static IHighlightingDefinition Load(string xml)
    {
        using var reader = XmlReader.Create(new StringReader(xml));
        return HighlightingLoader.Load(reader, HighlightingManager.Instance);
    }
    private const string JsonHighlighting = """
        <SyntaxDefinition name="Role JSON" xmlns="http://icsharpcode.net/sharpdevelop/syntaxdefinition/2008">
          <Color name="Key" foreground="#64508A"/><Color name="String" foreground="#8B4834"/><Color name="Value" foreground="#276389"/>
          <RuleSet>
            <Rule color="Key">"([^"\\]|\\.)*"\s*(?=:)</Rule>
            <Span color="String" begin="&quot;" end="&quot;"><RuleSet><Span begin="\\" end="."/></RuleSet></Span>
            <Rule color="Value">\b(true|false|null|-?\d+(\.\d+)?)\b</Rule>
          </RuleSet>
        </SyntaxDefinition>
        """;
    private const string MarkdownHighlighting = """
        <SyntaxDefinition name="Role Markdown" xmlns="http://icsharpcode.net/sharpdevelop/syntaxdefinition/2008">
          <Color name="Heading" foreground="#64508A" fontWeight="bold"/><Color name="Code" foreground="#8B4834"/><Color name="Marker" foreground="#557F78"/>
          <RuleSet>
            <Rule color="Heading">^\s{0,3}\#{1,6}\s.*$</Rule>
            <Span color="Code" begin="\x60\x60\x60" end="\x60\x60\x60" multiline="true"/>
            <Span color="Code" begin="\x60" end="\x60"/>
            <Rule color="Marker">^\s*(&gt;|[-*+]|\d+\.)\s</Rule>
            <Rule color="Heading">\*\*.+?\*\*</Rule>
          </RuleSet>
        </SyntaxDefinition>
        """;
}
