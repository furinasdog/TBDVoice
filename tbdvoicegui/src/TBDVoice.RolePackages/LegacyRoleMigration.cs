using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Tomlyn;

namespace TBDVoice.Core;

/// <summary>Converts legacy input once. All normal package reads and writes use role.json.</summary>
public static class LegacyRoleMigration
{
    public static bool ConvertDirectory(string directory)
    {
        var legacy = RoleLibrary.LocalPath(directory, "role.toml");
        if (!File.Exists(legacy)) return false;
        if (new FileInfo(legacy).Length > 1024 * 1024) throw new InvalidDataException("旧角色清单不能超过 1 MiB。");
        var original = File.ReadAllBytes(legacy);
        var converted = new JsonObject();
        var aliases = new Dictionary<string, string> { ["prompt_template"] = "promptTemplate", ["prompt_parameters"] = "parameters", ["prompt_overrides"] = "promptOverrides",
            ["tts_model"] = "ttsModel", ["voice_state"] = "voiceState", ["idle_video"] = "idleVideo", ["voice_revision"] = "voiceRevision" };
        foreach (var (key, value) in Toml.ToModel(System.Text.Encoding.UTF8.GetString(original).TrimStart('\uFEFF')))
            converted[aliases.GetValueOrDefault(key, key)] = JsonSerializer.SerializeToNode(value, JsonFiles.Options);
        converted["formatVersion"] = 2;
        var name = converted["name"]?.GetValue<string>() ?? "";
        converted["id"] ??= Regex.Replace(name.ToLowerInvariant(), @"[^\p{L}\p{N}_-]+", "-").Trim('-');
        if (!converted.ContainsKey("promptTemplate")) converted["promptTemplate"] = null;
        var target = RoleLibrary.LocalPath(directory, "role.json"); byte[]? existing = null;
        if (File.Exists(target))
        {
            if (new FileInfo(target).Length > 1024 * 1024) throw new InvalidDataException("角色清单不能超过 1 MiB。");
            existing = File.ReadAllBytes(target);
            var current = JsonNode.Parse(System.Text.Encoding.UTF8.GetString(existing).TrimStart('\uFEFF')) as JsonObject ?? throw new InvalidDataException("role.json 须为对象。");
            if (!current.ContainsKey("promptTemplate")) current["promptTemplate"] = "jinja2";
            foreach (var (key, value) in current) converted[key] = value?.DeepClone();
        }
        var manifest = converted.Deserialize<RoleManifest>(JsonFiles.Options) ?? throw new InvalidDataException("旧角色配置为空。");
        RoleLibrary.ValidateManifest(manifest); _ = RoleLibrary.LocalPath(directory, manifest.Prompt, true);
        Backup(directory, ".role-migration/role.toml.bak", original);
        if (existing is not null) Backup(directory, ".role-migration/role.json.bak", existing);
        JsonFiles.Write(target, manifest);
        if (!File.ReadAllBytes(legacy).SequenceEqual(original)) throw new IOException("旧角色文件在迁移期间发生变化，已保留原件。");
        File.Delete(legacy); return true;
    }
    private static void Backup(string directory, string relative, byte[] bytes)
    {
        var path = RoleLibrary.LocalPath(directory, relative);
        if (File.Exists(path))
        {
            if (!File.ReadAllBytes(path).SequenceEqual(bytes)) throw new IOException("已有不同的迁移备份，未覆盖：" + path);
            return;
        }
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var stream = new FileStream(path, FileMode.CreateNew); stream.Write(bytes);
    }
}
