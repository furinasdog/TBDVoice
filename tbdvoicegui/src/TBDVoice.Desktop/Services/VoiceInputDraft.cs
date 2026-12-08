namespace TBDVoice.Desktop.Services;

/// <summary>Keeps cumulative speech in the composer without overwriting manual edits or resending a consumed segment.</summary>
internal sealed class VoiceInputDraft
{
    private string _prefix = "";
    private bool _active, _edited, _suppressed;
    public void Begin(string text) { _prefix = text; _active = true; _edited = _suppressed = false; }
    public void Edited() { if (_active) _edited = true; }
    public string? Preview(string text) => _active && !_edited && !_suppressed && text.Length > 0 ? Compose(text) : null;
    public string? Commit(string text)
    {
        var result = _active && !_edited && !_suppressed && text.Length > 0 ? Compose(text) : null;
        _active = false; return result;
    }
    public void Suppress() { _active = false; _suppressed = true; }
    public void Stop() => _active = false;
    private string Compose(string text) => _prefix.Length == 0 ? text : _prefix + (char.IsWhiteSpace(_prefix[^1]) ? "" : " ") + text;
}
