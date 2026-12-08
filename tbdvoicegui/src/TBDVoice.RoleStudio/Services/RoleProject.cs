using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TBDVoice.RoleStudio.Services;

public sealed record ProjectIssue(string File, string Message, bool IsError = true)
{
    public string Label => IsError ? "错误" : "提示";
}

public sealed class RoleProject
{
    private readonly Dictionary<string, string?> _baseline = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, byte[]> _originalReferences = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, byte[]> _pendingReferences = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _removedReferences = new(StringComparer.OrdinalIgnoreCase);
    private string _originalJson = "", _originalPrompt = "", _originalCredits = "";
    private string _originalPromptPath = "prompt.md";
    public string Root { get; }
    public string JsonText { get; set; } = "";
    public string PromptText { get; set; } = "";
    public string CreditsText { get; set; } = "";
    public bool JsonChanged => JsonText != _originalJson || _baseline.GetValueOrDefault("role.json") is null;
    public bool PromptChanged => PromptText != _originalPrompt || _baseline.GetValueOrDefault(_originalPromptPath) is null;
    public bool CreditsChanged => CreditsText != _originalCredits;
    public bool ReferencesChanged => _pendingReferences.Count > 0 || _removedReferences.Count > 0;
    public bool HasChanges => JsonText != _originalJson || PromptText != _originalPrompt || CreditsText != _originalCredits ||
        _pendingReferences.Count > 0 || _removedReferences.Count > 0 || _baseline.GetValueOrDefault("role.json") is null || _baseline.GetValueOrDefault(_originalPromptPath) is null;
    private RoleProject(string root) => Root = Path.GetFullPath(root);
    public static RoleProject Open(string directory)
    {
        var project = new RoleProject(directory);
        LegacyRoleMigration.ConvertDirectory(project.Root);
        var config = RoleLibrary.LocalPath(project.Root, "role.json");
        project.JsonText = ReadText(config);
        var manifest = project.TryManifest();
        project._originalPromptPath = manifest?.Prompt ?? "prompt.md";
        project.PromptText = project.ReadOptional(project._originalPromptPath);
        project.CreditsText = project.ReadOptional("CREDITS.md");
        project.Track("role.json"); project.Track(project._originalPromptPath); project.Track("CREDITS.md");
        foreach (var relative in RoleLibrary.ReferenceFiles(new(project.Root, manifest ?? new())))
        {
            var path = RoleLibrary.LocalPath(project.Root, relative, true);
            if (new FileInfo(path).Length > 64 * 1024 * 1024) throw new InvalidDataException("参考音频单个文件不能超过 64 MiB。");
            project._originalReferences.Add(relative.Replace('\\', '/'), File.ReadAllBytes(path)); project.Track(relative.Replace('\\', '/'));
        }
        project.RememberText(); return project;
    }
    public static RoleProject Create(string parent, RoleManifest manifest, string prompt, IEnumerable<ReferenceClip> clips)
    {
        RoleLibrary.ValidateManifest(manifest);
        var destination = RoleLibrary.LocalPath(Path.GetFullPath(parent), manifest.Id);
        if (Directory.Exists(destination) || File.Exists(destination)) throw new IOException("同名目录已经存在，请更换角色 ID 或保存位置。");
        Directory.CreateDirectory(parent);
        var temporary = Path.Combine(Path.GetFullPath(parent), ".create-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporary);
        try
        {
            JsonFiles.Write(Path.Combine(temporary, "role.json"), manifest);
            var promptPath = RoleLibrary.LocalPath(temporary, manifest.Prompt); Directory.CreateDirectory(Path.GetDirectoryName(promptPath)!);
            File.WriteAllText(promptPath, prompt, new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(temporary, "CREDITS.md"), $"# 资源来源\n\n角色：{manifest.Name}\n\n来源：{manifest.Source}\n\n制作：{manifest.Author}\n\n许可说明：{manifest.License}\n\n## 参考音频\n\n请记录参考音频的来源与使用范围。\n", new UTF8Encoding(false));
            foreach (var clip in clips)
            {
                var path = RoleLibrary.LocalPath(temporary, clip.Path); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllBytes(path, clip.Data);
            }
            var draft = Open(temporary); draft.RequireValid();
            Directory.Move(temporary, destination); return Open(destination);
        }
        finally { if (Directory.Exists(temporary)) Directory.Delete(temporary, true); }
    }
    private static string ReadText(string file)
    {
        if (new FileInfo(file).Length > 1024 * 1024) throw new InvalidDataException("文本文件不能超过 1 MiB。");
        return File.ReadAllText(file);
    }
    private string ReadOptional(string path)
    {
        var local = RoleLibrary.LocalPath(Root, path);
        return File.Exists(local) ? ReadText(local) : "";
    }
    private void Track(string path)
    {
        path = path.Replace('\\', '/');
        if (!_baseline.ContainsKey(path)) _baseline[path] = HashFile(RoleLibrary.LocalPath(Root, path));
    }
    private static string? HashFile(string path)
    {
        if (!File.Exists(path)) return null;
        using var file = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(file));
    }
    public RoleManifest Manifest()
    {
        using var json = JsonDocument.Parse(JsonText);
        if (json.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException("role.json 的根节点必须是对象。");
        CheckDuplicates(json.RootElement);
        return JsonSerializer.Deserialize<RoleManifest>(JsonText, JsonFiles.Options) ?? throw new InvalidDataException("角色清单不能为空。");
    }
    private static void CheckDuplicates(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in element.EnumerateObject())
            {
                if (!keys.Add(property.Name)) throw new InvalidDataException($"JSON 字段重复：{property.Name}");
                CheckDuplicates(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array) foreach (var item in element.EnumerateArray()) CheckDuplicates(item);
    }
    public RoleManifest? TryManifest() { try { return Manifest(); } catch (Exception ex) when (ex is JsonException or InvalidDataException) { return null; } }
    public static string Serialize(RoleManifest manifest) => JsonSerializer.Serialize(manifest, JsonFiles.Options);
    public void UpdateManifest(RoleManifest manifest)
    {
        _ = RoleLibrary.LocalPath(Root, manifest.Prompt);
        if (!manifest.Prompt.Equals(_originalPromptPath, StringComparison.OrdinalIgnoreCase) && File.Exists(RoleLibrary.LocalPath(Root, manifest.Prompt)))
            throw new IOException("新的提示词路径已有文件，请使用未占用的路径。");
        Track(manifest.Prompt);
        JsonText = Serialize(manifest);
    }
    public IEnumerable<string> ReferencePaths => _originalReferences.Keys.Concat(_pendingReferences.Keys)
        .Distinct(StringComparer.OrdinalIgnoreCase).Where(x => !_removedReferences.Contains(x)).Order(StringComparer.OrdinalIgnoreCase);
    public byte[] ReferenceBytes(string path) => _pendingReferences.TryGetValue(path, out var data) ? data : _originalReferences[path];
    public ReferenceClip Reference(string path) => ReferenceAudio.Read(path, ReferenceBytes(path));
    public void AddReference(ReferenceClip clip)
    {
        _ = RoleLibrary.LocalPath(Root, clip.Path);
        if (!clip.Path.Replace('\\', '/').StartsWith("references/", StringComparison.OrdinalIgnoreCase) || !clip.Path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("参考音频必须位于 references 目录并使用 WAV 格式。");
        Track(clip.Path); _pendingReferences[clip.Path] = clip.Data; _removedReferences.Remove(clip.Path); ReviseVoice();
    }
    public void RemoveReference(string path)
    {
        _pendingReferences.Remove(path); if (_originalReferences.ContainsKey(path)) _removedReferences.Add(path); ReviseVoice();
    }
    private void ReviseVoice()
    {
        if (TryManifest() is { } manifest) JsonText = Serialize(manifest with { VoiceRevision = "reference-" + Guid.NewGuid().ToString("N")[..12] });
    }
    public IReadOnlyList<ProjectIssue> Issues()
    {
        var issues = new List<ProjectIssue>(); RoleManifest manifest;
        try
        {
            manifest = Manifest(); RoleLibrary.ValidateManifest(manifest);
            if (!manifest.Prompt.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || manifest.Prompt.Equals("CREDITS.md", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("提示词须指向独立的 .md 文件，不能使用 CREDITS.md。");
            _ = RoleLibrary.LocalPath(Root, manifest.Prompt);
            foreach (var media in new[] { manifest.Avatar, manifest.Portrait, manifest.Scene, manifest.IdleVideo })
                if (media.Length > 0) _ = RoleLibrary.LocalPath(Root, media, true);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or ArgumentException)
        { issues.Add(new("role.json", ex.Message)); return issues; }
        if (Encoding.UTF8.GetByteCount(JsonText) > 1024 * 1024) issues.Add(new("role.json", "角色清单不能超过 1 MiB。"));
        if (string.IsNullOrWhiteSpace(PromptText)) issues.Add(new(manifest.Prompt, "请填写角色提示词。"));
        if (Encoding.UTF8.GetByteCount(PromptText) > 1024 * 1024) issues.Add(new(manifest.Prompt, "提示词不能超过 1 MiB。"));
        if (Encoding.UTF8.GetByteCount(CreditsText) > 1024 * 1024) issues.Add(new("CREDITS.md", "来源说明不能超过 1 MiB。"));
        try { _ = Role.RenderPrompt(PromptText, manifest); }
        catch (InvalidDataException ex) { issues.Add(new(manifest.Prompt, ex.Message)); }
        double total = 0;
        foreach (var path in ReferencePaths)
        {
            try { total += Reference(path).Seconds; }
            catch (Exception ex) when (ex is FormatException or InvalidDataException or ArgumentException or EndOfStreamException)
            { issues.Add(new(path, "无法读取 WAV 音频：" + ex.Message)); }
        }
        if (ReferencePaths.Any() && (total < 5 || total > 60.05)) issues.Add(new("references", $"参考音频合计 {total:0.0} 秒，需要 5–60 秒。"));
        if (!ReferencePaths.Any()) issues.Add(new("references", "未添加参考音频，客户端将使用默认音色。", false));
        if (string.IsNullOrWhiteSpace(manifest.Source)) issues.Add(new("role.json", "尚未填写角色来源。", false));
        return issues;
    }
    private void RequireValid()
    {
        var errors = Issues().Where(x => x.IsError).ToArray();
        if (errors.Length > 0) throw new InvalidDataException(string.Join("\n", errors.Select(x => x.File + "：" + x.Message)));
    }
    public void Save()
    {
        RequireValid(); var manifest = Manifest();
        if (!manifest.Prompt.Equals(_originalPromptPath, StringComparison.OrdinalIgnoreCase) && File.Exists(RoleLibrary.LocalPath(Root, manifest.Prompt)))
            throw new IOException("新的提示词路径已有文件，请使用未占用的路径，避免覆盖其他文档。");
        Track(manifest.Prompt);
        foreach (var (path, expected) in _baseline)
            if (HashFile(RoleLibrary.LocalPath(Root, path)) != expected) throw new IOException($"文件已在外部更改：{path}。请重新打开角色，避免覆盖外部修改。");
        var files = new Dictionary<string, byte[]?>(StringComparer.OrdinalIgnoreCase)
        {
            ["role.json"] = Encoding.UTF8.GetBytes(JsonText), [manifest.Prompt] = Encoding.UTF8.GetBytes(PromptText), ["CREDITS.md"] = Encoding.UTF8.GetBytes(CreditsText)
        };
        foreach (var (path, bytes) in _pendingReferences) files[path] = bytes;
        foreach (var path in _removedReferences) files[path] = null;
        Commit(files);
        _originalPromptPath = manifest.Prompt;
        foreach (var path in _removedReferences) _originalReferences.Remove(path);
        foreach (var (path, bytes) in _pendingReferences) _originalReferences[path] = bytes;
        _removedReferences.Clear(); _pendingReferences.Clear();
        _baseline.Clear(); foreach (var path in files.Keys.Concat(_originalReferences.Keys)) Track(path);
        RememberText();
    }
    private void RememberText() { _originalJson = JsonText; _originalPrompt = PromptText; _originalCredits = CreditsText; }
    private void Commit(Dictionary<string, byte[]?> files)
    {
        var stage = Path.Combine(Root, ".studio-save-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(stage);
        var committed = new List<(string Target, string Backup, bool HadOriginal)>(); var keepRecovery = false;
        try
        {
            foreach (var (relative, bytes) in files)
            {
                _ = RoleLibrary.LocalPath(Root, relative);
                if (bytes is null) continue;
                var pending = Path.Combine(stage, "new", relative); Directory.CreateDirectory(Path.GetDirectoryName(pending)!); File.WriteAllBytes(pending, bytes);
            }
            // Write the manifest last, after its referenced content is in place.
            foreach (var (relative, bytes) in files.OrderBy(x => x.Key.Equals("role.json", StringComparison.OrdinalIgnoreCase)))
            {
                var target = RoleLibrary.LocalPath(Root, relative); var backup = Path.Combine(stage, "old", relative);
                var exists = File.Exists(target);
                if (exists) { Directory.CreateDirectory(Path.GetDirectoryName(backup)!); File.Move(target, backup); }
                committed.Add((target, backup, exists));
                if (bytes is not null) { Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Move(Path.Combine(stage, "new", relative), target); }
            }
        }
        catch (Exception original)
        {
            try
            {
                foreach (var (target, backup, existed) in committed.AsEnumerable().Reverse())
                { if (File.Exists(target)) File.Delete(target); if (existed) File.Move(backup, target); }
            }
            catch (Exception rollback) { keepRecovery = true; throw new IOException($"保存未完成，备份已保留在 {stage}", new AggregateException(original, rollback)); }
            throw;
        }
        finally { if (!keepRecovery && Directory.Exists(stage)) Directory.Delete(stage, true); }
    }
    public void Export(string destination)
    {
        var full = Path.GetFullPath(destination);
        if (!full.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || full.StartsWith(Root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请将角色包导出为角色目录以外的 .zip 文件。");
        Save(); var temporary = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(destination))!, ".export-" + Guid.NewGuid().ToString("N") + ".zip");
        try { RoleLibrary.Export(RoleLibrary.Load(Root), temporary); File.Move(temporary, destination, true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
