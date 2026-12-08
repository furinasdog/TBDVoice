using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TBDVoice.Core;

public sealed record RoleManifest
{
    public int FormatVersion { get; init; } = 2;
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public string Source { get; init; } = "";
    public string Author { get; init; } = "";
    public string License { get; init; } = "";
    public string Prompt { get; init; } = "prompt.md";
    public string Avatar { get; init; } = "";
    public string Portrait { get; init; } = "";
    public string Scene { get; init; } = "";
    public string IdleVideo { get; init; } = "";
    public string Accent { get; init; } = "#62548B";
    public string Greeting { get; init; } = "你好。今天想聊些什么？";
    public string[] Hotwords { get; init; } = [];
    public string VoiceRevision { get; init; } = "";
    public Dictionary<string, string> Parameters { get; init; } = [];
    public Dictionary<string, string> PromptOverrides { get; init; } = [];
    public string? PromptTemplate { get; init; } = "jinja2";
    [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalProperties { get; init; }
}

public sealed record Role(string Directory, RoleManifest Manifest)
{
    public string FilePath(string relative, bool required = false) => RoleLibrary.LocalPath(Directory, relative, required);
    public override string ToString() => Manifest.Name;
    public string SystemPrompt()
    {
        var text = File.ReadAllText(FilePath(Manifest.Prompt, true));
        return RenderPrompt(text, Manifest);
    }
    public static string RenderPrompt(string text, RoleManifest manifest)
    {
        var parameters = new Dictionary<string, string>(manifest.Parameters)
        {
            ["date"] = DateTime.Now.ToString("yyyy年MM月dd日"), ["time"] = DateTime.Now.ToString("HH:mm")
        };
        string Render(string value)
        {
            if (manifest.PromptTemplate is null) return value;
            value = Regex.Replace(value, @"\{\{\s*(\w+)\s*\}\}", m => parameters.TryGetValue(m.Groups[1].Value, out var v)
                ? v : throw new InvalidDataException($"角色模板缺少参数：{m.Groups[1].Value}"));
            if (value.Contains("{%", StringComparison.Ordinal) || value.Contains("{{", StringComparison.Ordinal))
                throw new InvalidDataException("此角色使用了暂不支持的 Jinja 模板语法，请改为 {{ 参数名 }}。");
            return value;
        }
        var dialogue = manifest.PromptOverrides.GetValueOrDefault("dialogue", "像面对面聊天一样接话。平时一两句话，有必要时再详细说明。保持角色的语气，不要重复对方的话，不要编造自己不知道的近况。");
        var output = manifest.PromptOverrides.GetValueOrDefault("output", "只输出可直接朗读的中文对白，不写动作、旁白、Markdown 或表情符号。");
        return Render(text) + "\n\n" + Render(dialogue) + "\n" + Render(output) + "\n用户明确结束聊天时，在告别语末尾添加 <exit>。";
    }
}

public sealed class RoleLibrary(string root)
{
    public string Root { get; } = Path.GetFullPath(root);
    public IReadOnlyList<Role> List()
    {
        System.IO.Directory.CreateDirectory(Root);
        foreach (var directory in System.IO.Directory.EnumerateDirectories(Root).Where(d => !Path.GetFileName(d).StartsWith('.')))
            LegacyRoleMigration.ConvertDirectory(directory);
        return System.IO.Directory.EnumerateDirectories(Root).Where(d => !Path.GetFileName(d).StartsWith('.'))
            .Where(d => File.Exists(Path.Combine(d, "role.json")))
            .Select(Load).OrderBy(r => r.Manifest.Id == "bronya" ? 0 : 1).ThenBy(r => r.Manifest.Name).ToArray();
    }
    public static Role Load(string directory)
    {
        RejectLink(directory);
        const string config = "role.json";
        if (new FileInfo(LocalPath(directory, config, true)).Length > 1024 * 1024) throw new InvalidDataException("角色清单不能超过 1 MiB。");
        var manifest = JsonFiles.Read<RoleManifest>(LocalPath(directory, config, true));
        ValidateManifest(manifest);
        _ = LocalPath(directory, manifest.Prompt, true);
        if (new FileInfo(LocalPath(directory, manifest.Prompt, true)).Length > 1024 * 1024) throw new InvalidDataException("角色提示词不能超过 1 MiB。");
        foreach (var asset in new[] { manifest.Avatar, manifest.Portrait, manifest.Scene, manifest.IdleVideo })
            if (asset.Length > 0) _ = LocalPath(directory, asset, true);
        return new(Path.GetFullPath(directory), manifest);
    }
    public static void ValidateManifest(RoleManifest manifest)
    {
        if (manifest.FormatVersion != 2 || !Regex.IsMatch(manifest.Id, @"^[\p{L}\p{N}][\p{L}\p{N}_-]{0,63}$") ||
            string.IsNullOrWhiteSpace(manifest.Name) || IsDevice(manifest.Id)) throw new InvalidDataException("角色名称、ID 或格式版本无效。");
        if (new[] { manifest.Description, manifest.Source, manifest.Author, manifest.License, manifest.Prompt, manifest.Avatar, manifest.Portrait, manifest.Scene, manifest.IdleVideo, manifest.Greeting }.Any(s => s is null) ||
            manifest.Hotwords is null || manifest.Parameters is null || manifest.PromptOverrides is null || manifest.Hotwords.Any(w => string.IsNullOrWhiteSpace(w)) ||
            manifest.VoiceRevision is null || !Regex.IsMatch(manifest.VoiceRevision, @"^[A-Za-z0-9._-]{0,64}$") ||
            !Regex.IsMatch(manifest.Accent ?? "", @"^#[0-9a-fA-F]{6}$")) throw new InvalidDataException("角色媒体、热词、模板参数或强调色无效。");
        if (manifest.Parameters.Any(p => p.Value is null) || manifest.PromptOverrides.Any(p => p.Value is null))
            throw new InvalidDataException("模板参数和对话规则必须是字符串。");
        if (manifest.PromptTemplate is not (null or "jinja2") || (manifest.PromptTemplate is null && manifest.Parameters.Count > 0))
            throw new InvalidDataException("promptTemplate 应为 jinja2；禁用模板时不能设置 parameters。");
    }
    public Role Import(string archivePath)
    {
        System.IO.Directory.CreateDirectory(Root);
        var staging = Path.Combine(Root, ".import-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(staging);
        try
        {
            using var zip = ZipFile.OpenRead(archivePath);
            if (zip.Entries.Count > 4096 || zip.Entries.Sum(e => e.Length) > 1024L * 1024 * 1024)
                throw new InvalidDataException("角色包不能超过 1 GiB 或 4096 项。");
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long written = 0;
            foreach (var entry in zip.Entries)
            {
                var type = (entry.ExternalAttributes >> 16) & 0xF000;
                if (type is not (0 or 0x8000 or 0x4000) || (entry.ExternalAttributes & 0x400) != 0)
                    throw new InvalidDataException("角色包不能包含链接。");
                var name = entry.FullName.TrimEnd('/');
                var target = LocalPath(staging, name);
                if (!paths.Add(target)) throw new InvalidDataException("角色包存在重复路径。");
                if (entry.FullName.EndsWith('/')) { System.IO.Directory.CreateDirectory(target); continue; }
                System.IO.Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using var source = entry.Open();
                using var file = new FileStream(target, FileMode.CreateNew);
                var buffer = new byte[65536];
                int count;
                while ((count = source.Read(buffer)) > 0)
                {
                    written += count;
                    if (written > 1024L * 1024 * 1024) throw new InvalidDataException("角色包解压内容超出上限。");
                    file.Write(buffer, 0, count);
                }
            }
            var candidates = System.IO.Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories)
                .Where(p => Path.GetFileName(p) is "role.json" or "role.toml").Select(p => Path.GetDirectoryName(p)!).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (candidates.Length != 1) throw new InvalidDataException("角色包需要且只能包含一个角色的 role.json。");
            LegacyRoleMigration.ConvertDirectory(candidates[0]);
            var role = Load(candidates[0]);
            var destination = Path.Combine(Root, role.Manifest.Id);
            if (System.IO.Directory.Exists(destination)) throw new InvalidDataException("同名角色已存在，请先修改角色包 ID。");
            // Normalize legacy packages so portable assets and metadata use one schema.
            JsonFiles.Write(Path.Combine(role.Directory, "role.json"), role.Manifest);
            if (File.Exists(Path.Combine(role.Directory, "role.toml"))) File.Delete(Path.Combine(role.Directory, "role.toml"));
            System.IO.Directory.Move(role.Directory, destination);
            return Load(destination);
        }
        finally { if (System.IO.Directory.Exists(staging)) System.IO.Directory.Delete(staging, true); }
    }
    public static void Export(Role role, string destination)
    {
        using var file = new FileStream(destination, FileMode.CreateNew);
        using var zip = new ZipArchive(file, ZipArchiveMode.Create);
        using (var writer = new StreamWriter(zip.CreateEntry("role.json").Open()))
        {
            var extensions = role.Manifest.AdditionalProperties?.Where(x => x.Key is not ("voice" or "voiceState")).ToDictionary();
            writer.Write(System.Text.Json.JsonSerializer.Serialize(role.Manifest with { AdditionalProperties = extensions }, JsonFiles.Options));
        }
        var assets = new[] { role.Manifest.Prompt, role.Manifest.Avatar, role.Manifest.Portrait, role.Manifest.Scene, role.Manifest.IdleVideo }
            .Where(s => s.Length > 0).Concat(ReferenceFiles(role)).Concat(File.Exists(Path.Combine(role.Directory, "CREDITS.md")) ? ["CREDITS.md"] : [])
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var path in assets) zip.CreateEntryFromFile(LocalPath(role.Directory, path, true), path.Replace('\\', '/'));
    }
    public static IEnumerable<string> ReferenceFiles(Role role)
    {
        var directory = Path.Combine(role.Directory, "references");
        if (!System.IO.Directory.Exists(directory)) return [];
        RejectLink(directory);
        return System.IO.Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Where(f => Path.GetExtension(f).Equals(".wav", StringComparison.OrdinalIgnoreCase))
            .Select(f => Path.GetRelativePath(role.Directory, f)).ToArray();
    }
    public static string LocalPath(string root, string relative, bool required = false)
    {
        if (string.IsNullOrEmpty(relative)) throw new InvalidDataException("角色资源路径不能为空。");
        var parts = relative.Replace('\\', '/').Split('/');
        if (parts.Length == 0 || parts.Any(p => string.IsNullOrWhiteSpace(p) || p is "." or ".." ||
            p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || p.EndsWith('.') || p.EndsWith(' ') || IsDevice(p)))
            throw new InvalidDataException("角色包包含无效路径。");
        var path = Path.GetFullPath(root);
        RejectLink(path);
        foreach (var part in parts) { path = Path.Combine(path, part); RejectLink(path); }
        if (required && !File.Exists(path)) throw new InvalidDataException($"角色包缺少文件：{relative}");
        return path;
    }
    private static bool IsDevice(string p) => Regex.IsMatch(p.Split('.')[0], @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])$", RegexOptions.IgnoreCase);
    private static void RejectLink(string path)
    {
        if ((File.Exists(path) || System.IO.Directory.Exists(path)) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("角色资源不能使用文件链接。");
    }
}
