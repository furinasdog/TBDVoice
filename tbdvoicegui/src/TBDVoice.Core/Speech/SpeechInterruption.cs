namespace TBDVoice.Core.Speech;

/// <summary>Mirrors the CLI's textual echo/backchannel guard before interrupting a reply.</summary>
public static class SpeechInterruption
{
    private const string Fillers = "嗯啊哦呃唔额欸诶哎哈";
    private static readonly HashSet<string> Backchannels = ["好的", "对对", "是是", "是的", "明白", "收到"];
    private static readonly HashSet<string> StopWords = ["停", "喂", "等等", "等下", "先等", "停下", "暂停", "不对", "别说", "我来"];

    public static bool IsInterruption(string transcript, string echoText, bool final)
    {
        static string Normalize(string value) => string.Concat(value.ToLowerInvariant().Where(char.IsLetterOrDigit));
        var words = Normalize(transcript).Trim(Fillers.ToCharArray());
        if (Backchannels.Contains(words) || (!StopWords.Contains(words) && words.Length < (final ? 2 : 3))) return false;
        var echo = Normalize(echoText);
        if (echo.Contains(words, StringComparison.Ordinal)) return false;
        var previous = new int[echo.Length + 1]; var longest = 0;
        foreach (var letter in words)
        {
            var current = new int[echo.Length + 1];
            for (var i = 1; i <= echo.Length; i++)
                if (letter == echo[i - 1]) { current[i] = previous[i - 1] + 1; longest = Math.Max(longest, current[i]); }
            previous = current;
        }
        return longest < 4 || longest < words.Length * .8;
    }
}
