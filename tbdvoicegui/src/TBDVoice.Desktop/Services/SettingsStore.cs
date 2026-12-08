using System.IO;
using System.Security.Cryptography;
using System.Text;
using TBDVoice.Core;

namespace TBDVoice.Desktop.Services;

public sealed class SettingsStore
{
    public string Root { get; }
    public SettingsStore(string? root = null)
    {
        Root = root ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TBDVoice");
        Directory.CreateDirectory(Root);
    }
    public AppSettings? Load() => File.Exists(Path.Combine(Root, "settings.json")) ? JsonFiles.Read<AppSettings>(Path.Combine(Root, "settings.json")) : null;
    public string ReadKey()
    {
        var file = Path.Combine(Root, "credentials.dat");
        if (!File.Exists(file)) return "";
        return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(file), null, DataProtectionScope.CurrentUser));
    }
    public void Save(AppSettings settings, string key)
    {
        settings.Validate();
        if (string.IsNullOrWhiteSpace(key) || key.Any(char.IsWhiteSpace) || !key.IsAscii()) throw new ArgumentException("请填写有效的 API Key。");
        var protectedKey = ProtectedData.Protect(Encoding.UTF8.GetBytes(key), null, DataProtectionScope.CurrentUser);
        var target = Path.Combine(Root, "credentials.dat");
        var temp = target + ".tmp";
        File.WriteAllBytes(temp, protectedKey); File.Move(temp, target, true);
        JsonFiles.Write(Path.Combine(Root, "settings.json"), settings);
    }
    private static string LegacyVoiceKey(AppSettings settings, string key, Role role) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        settings.Endpoints().Origin + "|" + settings.WorkspaceId + "|" + key + "|" + settings.TtsModel + "|" + role.Manifest.Id)));
    public string VoiceKey(AppSettings settings, string key, Role role)
    {
        using var reference = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        reference.AppendData(Encoding.UTF8.GetBytes("pcm24k-v1\0" + role.Manifest.VoiceRevision + "\0"));
        foreach (var file in RoleLibrary.ReferenceFiles(role).Order(StringComparer.OrdinalIgnoreCase))
        {
            reference.AppendData(Encoding.UTF8.GetBytes(file.Replace('\\', '/').ToLowerInvariant() + "\0"));
            using var input = File.OpenRead(role.FilePath(file, true)); reference.AppendData(SHA256.HashData(input));
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(LegacyVoiceKey(settings, key, role) + "|" + Convert.ToHexString(reference.GetHashAndReset()))));
    }
    public string? Voice(AppSettings settings, string key, Role role, string? registrationKey = null)
    {
        var path = Path.Combine(Root, "voices.json");
        if (!File.Exists(path) || !RoleLibrary.ReferenceFiles(role).Any()) return null;
        var voices = JsonFiles.Read<Dictionary<string, string>>(path); var targetKey = registrationKey ?? VoiceKey(settings, key, role);
        if (voices.TryGetValue(targetKey, out var voice)) return voice;
        // One-time adoption preserves existing unversioned roles. Explicitly revised references never reuse legacy IDs.
        var legacy = LegacyVoiceKey(settings, key, role);
        if (role.Manifest.VoiceRevision.Length > 0 || !voices.Remove(legacy, out voice)) return null;
        voices[targetKey] = voice; JsonFiles.Write(path, voices); return voice;
    }
    public void SaveVoice(AppSettings settings, string key, Role role, string voice)
    {
        SaveVoice(VoiceKey(settings, key, role), voice);
    }
    public void SaveVoice(string registrationKey, string voice)
    {
        var path = Path.Combine(Root, "voices.json");
        var voices = File.Exists(path) ? JsonFiles.Read<Dictionary<string, string>>(path) : [];
        voices[registrationKey] = voice; JsonFiles.Write(path, voices);
    }
    public RoleLibrary InstallRoles()
    {
        var library = new RoleLibrary(Path.Combine(Root, "roles"));
        Directory.CreateDirectory(library.Root);
        var bundled = Path.Combine(AppContext.BaseDirectory, "roles");
        var updatePath = Path.Combine(bundled, "reference-updates.json");
        var updates = File.Exists(updatePath) ? JsonFiles.Read<BundledReferenceUpdate[]>(updatePath) : [];
        if (Directory.Exists(bundled))
            foreach (var role in new RoleLibrary(bundled).List())
            {
                var destination = Path.Combine(library.Root, role.Manifest.Id);
                if (Directory.Exists(destination)) { BundledReferenceUpdates.Apply(role, destination, updates); continue; }
                var temporary = Path.Combine(library.Root, ".install-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(temporary);
                try
                {
                    foreach (var file in Directory.EnumerateFiles(role.Directory, "*", SearchOption.AllDirectories))
                    {
                        var relative = Path.GetRelativePath(role.Directory, file);
                        var target = RoleLibrary.LocalPath(temporary, relative);
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(file, target);
                    }
                    Directory.Move(temporary, destination);
                }
                finally { if (Directory.Exists(temporary)) Directory.Delete(temporary, true); }
            }
        return library;
    }
    public static string FindModels()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var models = Path.Combine(dir.FullName, "models");
            if (File.Exists(Path.Combine(models, "encoder_adaptor.int8.onnx"))) return models;
            dir = dir.Parent;
        }
        return Path.Combine(AppContext.BaseDirectory, "models");
    }
}

file static class TextExtensions
{
    public static bool IsAscii(this string value) => value.All(c => c <= 127 && !char.IsControl(c));
}
