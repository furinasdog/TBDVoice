using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TBDVoice.Core.Speech;

public sealed class QwenTokenizer
{
    private readonly Dictionary<string, long> _vocab;
    private readonly Dictionary<long, string> _inverse;
    private readonly Dictionary<string, int> _ranks = [];
    private readonly Dictionary<byte, char> _byteChars = [];
    private readonly Dictionary<char, byte> _charBytes = [];
    private readonly Dictionary<string, long> _special = [];
    private static readonly Regex Pieces = new(@"(?i:'s|'t|'re|'ve|'m|'ll|'d)|[^\r\n\p{L}\p{N}]?\p{L}+|\p{N}| ?[^\s\p{L}\p{N}]+[\r\n]*|\s*[\r\n]+|\s+(?!\S)|\s+", RegexOptions.Compiled);
    public QwenTokenizer(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var model = doc.RootElement.GetProperty("model");
        _vocab = model.GetProperty("vocab").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetInt64());
        _inverse = _vocab.ToDictionary(p => p.Value, p => p.Key);
        var rank = 0;
        foreach (var merge in model.GetProperty("merges").EnumerateArray())
        {
            var key = merge.ValueKind == JsonValueKind.Array ? string.Join(" ", merge.EnumerateArray().Select(x => x.GetString())) : merge.GetString()!;
            _ranks[key] = rank++;
        }
        foreach (var added in doc.RootElement.GetProperty("added_tokens").EnumerateArray())
            _special[added.GetProperty("content").GetString()!] = added.GetProperty("id").GetInt64();
        var bytes = Enumerable.Range(33, 94).Concat(Enumerable.Range(161, 12)).Concat(Enumerable.Range(174, 82)).ToList();
        var chars = bytes.ToList(); var n = 0;
        for (var b = 0; b < 256; b++) if (!bytes.Contains(b)) { bytes.Add(b); chars.Add(256 + n++); }
        for (var i = 0; i < bytes.Count; i++) { _byteChars[(byte)bytes[i]] = (char)chars[i]; _charBytes[(char)chars[i]] = (byte)bytes[i]; }
    }
    public long[] Encode(string text)
    {
        var ids = new List<long>();
        var splits = Regex.Split(text, "(" + string.Join("|", _special.Keys.Select(Regex.Escape)) + ")");
        foreach (var split in splits)
        {
            if (_special.TryGetValue(split, out var special)) { ids.Add(special); continue; }
            foreach (Match match in Pieces.Matches(split))
            {
                var parts = Encoding.UTF8.GetBytes(match.Value).Select(b => _byteChars[b].ToString()).ToList();
                while (parts.Count > 1)
                {
                    var best = int.MaxValue; var index = -1;
                    for (var i = 0; i < parts.Count - 1; i++)
                        if (_ranks.TryGetValue(parts[i] + " " + parts[i + 1], out var r) && r < best) { best = r; index = i; }
                    if (index < 0) break;
                    parts[index] += parts[index + 1]; parts.RemoveAt(index + 1);
                }
                ids.AddRange(parts.Select(p => _vocab[p]));
            }
        }
        return ids.ToArray();
    }
    public string Decode(IEnumerable<long> ids)
    {
        var bytes = new List<byte>();
        foreach (var id in ids) if (_inverse.TryGetValue(id, out var word)) bytes.AddRange(word.Select(c => _charBytes[c]));
        return Encoding.UTF8.GetString(bytes.ToArray()).Trim();
    }
}
