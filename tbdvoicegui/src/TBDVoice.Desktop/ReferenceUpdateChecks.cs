using System.Security.Cryptography;
using System.Text;
using TBDVoice.Core;
using TBDVoice.Desktop.Services;

namespace TBDVoice.Desktop;

internal static class ReferenceUpdateChecks
{
    internal static void Run(string root, AppSettings settings, string key, Action<bool, string> check)
    {
        var bundled = RoleLibrary.Load(Path.Combine(AppContext.BaseDirectory, "roles", "march-7th"));
        var reference = RoleLibrary.ReferenceFiles(bundled).Single().Replace('\\', '/');
        string Hash(string path) { using var stream = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(stream)); }
        Role Fixture(string suffix, byte[]? audio)
        {
            var target = Path.Combine(root, "reference-" + suffix);
            foreach (var file in Directory.EnumerateFiles(bundled.Directory, "*", SearchOption.AllDirectories))
            {
                var destination = RoleLibrary.LocalPath(target, Path.GetRelativePath(bundled.Directory, file));
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!); File.Copy(file, destination);
            }
            JsonFiles.Write(Path.Combine(target, "role.json"), bundled.Manifest with { VoiceRevision = "" });
            if (audio is not null) File.WriteAllBytes(RoleLibrary.LocalPath(target, reference), audio);
            return RoleLibrary.Load(target);
        }
        var old = Fixture("old", [1, 2, 3, 4]);
        var oldHash = Hash(old.FilePath(reference)); var sourceHash = Hash(bundled.FilePath(reference));
        var update = new BundledReferenceUpdate(bundled.Manifest.Id, "", bundled.Manifest.VoiceRevision, reference,
            [new(reference, oldHash, sourceHash), new("prompt.md", Hash(bundled.FilePath("prompt.md")), Hash(bundled.FilePath("prompt.md")))]);
        File.AppendAllText(old.FilePath("prompt.md"), "\nuser-custom-prompt");
        BundledReferenceUpdates.Apply(bundled, old.Directory, [update]);
        var upgraded = RoleLibrary.Load(old.Directory);
        check(upgraded.Manifest.VoiceRevision == bundled.Manifest.VoiceRevision && Hash(upgraded.FilePath(reference)) == sourceHash,
            "known bundled reference is upgraded with a new voice revision");
        check(File.ReadAllText(upgraded.FilePath("prompt.md")).EndsWith("user-custom-prompt", StringComparison.Ordinal), "reference upgrade preserves user prompt changes");
        BundledReferenceUpdates.Apply(bundled, old.Directory, [update]);
        var custom = Fixture("custom", [9, 8, 7]);
        BundledReferenceUpdates.Apply(bundled, custom.Directory, [update]);
        check(RoleLibrary.Load(custom.Directory).Manifest.VoiceRevision == "" && File.ReadAllBytes(custom.FilePath(reference)).SequenceEqual(new byte[] { 9, 8, 7 }),
            "custom reference audio is not overwritten");
        var interrupted = Fixture("interrupted-update", null);
        BundledReferenceUpdates.Apply(bundled, interrupted.Directory, [update]);
        check(RoleLibrary.Load(interrupted.Directory).Manifest.VoiceRevision == bundled.Manifest.VoiceRevision, "reference update resumes after audio replacement");

        string Legacy(Role role) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            settings.Endpoints().Origin + "|" + settings.WorkspaceId + "|" + key + "|" + settings.TtsModel + "|" + role.Manifest.Id)));
        var store = new SettingsStore(Path.Combine(root, "voice-migration"));
        JsonFiles.Write(Path.Combine(store.Root, "voices.json"), new Dictionary<string, string> { [Legacy(custom)] = "old-cached-voice" });
        check(store.Voice(settings, key, custom) == "old-cached-voice", "unversioned legacy voice is adopted once without reupload");
        File.WriteAllBytes(custom.FilePath(reference), [9, 8, 7, 6]);
        check(store.Voice(settings, key, custom) is null, "changed audio invalidates voice cache even with the same filename");
        JsonFiles.Write(Path.Combine(store.Root, "voices.json"), new Dictionary<string, string> { [Legacy(bundled)] = "old-electronic-voice" });
        check(store.Voice(settings, key, bundled) is null, "new March 7th revision never adopts the old voice ID");
        store.SaveVoice(settings, key, bundled, "new-reference-voice");
        check(store.Voice(settings, key, bundled) == "new-reference-voice", "new reference voice is reused after registration");

        var shipped = JsonFiles.Read<BundledReferenceUpdate[]>(Path.Combine(AppContext.BaseDirectory, "roles", "reference-updates.json"));
        check(shipped.Any(rule => rule.RoleId == bundled.Manifest.Id && rule.ToRevision == bundled.Manifest.VoiceRevision &&
            rule.Files.Any(file => file.Path == reference && file.Sha256.Equals(sourceHash, StringComparison.OrdinalIgnoreCase))), "shipped update manifest matches the new reference audio");
    }
}
