using System.Security.Cryptography;
using TBDVoice.Core;

namespace TBDVoice.Desktop.Services;

internal sealed record ReferenceAssetUpdate(string Path, string PreviousSha256, string Sha256);
internal sealed record BundledReferenceUpdate(string RoleId, string FromRevision, string ToRevision, string ReferencePath, ReferenceAssetUpdate[] Files);

internal static class BundledReferenceUpdates
{
    internal static void Apply(Role bundled, string destination, IEnumerable<BundledReferenceUpdate> updates)
    {
        foreach (var update in updates.Where(x => x.RoleId == bundled.Manifest.Id && x.ToRevision == bundled.Manifest.VoiceRevision))
        {
            var installed = RoleLibrary.Load(destination);
            if (installed.Manifest.VoiceRevision != update.FromRevision) continue;
            var references = RoleLibrary.ReferenceFiles(installed).ToArray();
            if (references.Length != 1 || !references[0].Replace('\\', '/').Equals(update.ReferencePath.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase)) continue;
            var reference = update.Files.Single(x => x.Path == update.ReferencePath);
            var installedHash = Hash(installed.FilePath(reference.Path, true));
            if (!Matches(installedHash, reference.PreviousSha256) && !Matches(installedHash, reference.Sha256)) continue;
            // Validate the shipped update before changing any installed file. Modified user files are preserved.
            foreach (var asset in update.Files)
                if (!Matches(Hash(bundled.FilePath(asset.Path, true)), asset.Sha256)) throw new InvalidDataException("自带角色参考音频更新校验失败。");
            foreach (var asset in update.Files)
            {
                var target = installed.FilePath(asset.Path);
                if (!File.Exists(target) || !Matches(Hash(target), asset.PreviousSha256)) continue;
                var temporary = target + ".update-" + Guid.NewGuid().ToString("N");
                try { File.Copy(bundled.FilePath(asset.Path, true), temporary); File.Move(temporary, target, true); }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }
            // A restart after replacing audio but before writing the manifest safely completes this step.
            JsonFiles.Write(Path.Combine(destination, "role.json"), installed.Manifest with { VoiceRevision = update.ToRevision });
        }
    }
    private static string Hash(string file) { using var input = File.OpenRead(file); return Convert.ToHexString(SHA256.HashData(input)); }
    private static bool Matches(string actual, string expected) => actual.Equals(expected, StringComparison.OrdinalIgnoreCase);
}
