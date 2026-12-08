using System.ComponentModel;
using System.Windows;
using System.Windows.Media;

namespace TBDVoice.Desktop;

public sealed class ConversationMessage(string speaker, string text, bool isUser) : INotifyPropertyChanged
{
    private string _text = text;
    private static readonly Brush UserBackground = new SolidColorBrush(Color.FromRgb(237, 233, 244));
    public string Speaker { get; } = speaker;
    public bool HasText => _text.Length > 0;
    public string Text => HasText ? _text : "正在思考…";
    public HorizontalAlignment Alignment => isUser ? HorizontalAlignment.Right : HorizontalAlignment.Left;
    public Brush Background => isUser ? UserBackground : Brushes.White;
    public event PropertyChangedEventHandler? PropertyChanged;
    public void Append(string text) => SetText(_text + text);
    public void SetText(string text)
    {
        _text = text;
        PropertyChanged?.Invoke(this, new(nameof(Text)));
    }
}
