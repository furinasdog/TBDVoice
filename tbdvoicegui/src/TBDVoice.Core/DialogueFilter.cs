using System.Globalization;
using System.Text;

namespace TBDVoice.Core;

/// <summary>Holds partial protocol markers across SSE deltas; removes emoji before speech.</summary>
public sealed class DialogueFilter
{
    private readonly StringBuilder _pending = new();
    public bool Ended { get; private set; }
    public string Push(string text, bool final = false)
    {
        _pending.Append(text);
        var value = _pending.ToString();
        var exit = value.IndexOf("<exit>", StringComparison.OrdinalIgnoreCase);
        if (exit >= 0) { Ended = true; value = value[..exit]; _pending.Clear(); }
        else
        {
            var hold = 0;
            if (!final)
                for (var i = 1; i < 6 && i <= value.Length; i++)
                    if ("<exit>".StartsWith(value[^i..], StringComparison.OrdinalIgnoreCase)) hold = i;
            _pending.Clear(); if (hold > 0) _pending.Append(value[^hold..]);
            value = value[..(value.Length - hold)];
        }
        var clean = new StringBuilder();
        foreach (var rune in value.EnumerateRunes())
        {
            var n = rune.Value;
            if (n is >= 0x1F000 and <= 0x1FAFF or >= 0x2600 and <= 0x27BF or 0xFE0F or 0x200D or 0x20E3) continue;
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control && n is not (10 or 13 or 9)) continue;
            clean.Append(rune);
        }
        return clean.ToString();
    }
}
