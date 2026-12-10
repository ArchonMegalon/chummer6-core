using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class CharacterCreationRuleSourceCaptureTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ArchiveRestore1257_prepared_reads_preserve_bytes_and_reject_changed_recipe(bool nativePreparation)
    {
        using var fixture = new Fixture();
        Assert.IsTrue(fixture.Resolver().TryCaptureRuleSources(fixture.Character, out var original));
        byte[] encoded = original!.ExportPrivateInputs();
        string digest = original.IntegrityDigest;
        Assert.IsTrue(RetainedCharacterRuleSourceInputs.Import(encoded, digest).IsPortable);
        using var preparation = nativePreparation
            ? RetainedCharacterRuleSourceInputs.BeginNativePlayInputPreparation(() => true) : null;
        using var imports = new FileSystemCharacterSourceDataResolver.PreparedRuleSourceImports();
        byte[] caller = encoded.ToArray();
        Assert.IsTrue(imports.TryRestore(caller, digest, out var first));
        Array.Fill(caller, (byte)0);
        CollectionAssert.AreEqual(encoded, first!.ExportPrivateInputs());
        Assert.IsTrue(imports.TryRestore(encoded, digest, out var second));
        Assert.AreNotSame(first, second);
        CollectionAssert.AreEqual(encoded, second!.ExportPrivateInputs());
        byte[] exported = second.ExportPrivateInputs();
        Array.Fill(exported, (byte)0);
        CollectionAssert.AreEqual(encoded, second.ExportPrivateInputs());

        var decoded = Decode654(encoded);
        decoded.Existence.Add(Path.Combine(decoded.Catalog.BaseDataPath, "unused-extra.xml"), false);
        byte[] changed = decoded.Build(portable: true).Export();
        string changedDigest = Digest(changed);
        // Canonical encoding and a recomputed digest alone must not admit an
        // invented observation. Every cold/native-prepared decode replays policy.
        _ = RetainedCharacterRuleSourceInputs.Import(changed, changedDigest);
        Assert.IsFalse(imports.TryRestore(changed, changedDigest, out _));
        Assert.IsFalse(imports.TryRestore(changed, digest, out _));
        byte[] trailing = [.. encoded, 0];
        Assert.IsFalse(imports.TryRestore(trailing, Digest(trailing), out _));
        Assert.IsTrue(imports.TryRestore(encoded, digest, out var final));
        CollectionAssert.AreEqual(encoded, final!.ExportPrivateInputs());
    }
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Restore1408_reobserves_complete_recipe_and_preserves_surviving_captures(bool nativePreparation)
    {
        using var fixture = new Fixture(selected: true);
        Assert.IsTrue(fixture.Resolver().TryCaptureRuleSources(fixture.Character, out var original));
        byte[] encoded = original!.ExportPrivateInputs();
        string digest = original.IntegrityDigest;
        Chummer.Application.Characters.CharacterCreationRuleSourceCapture? survivor;
        using (var preparation = nativePreparation
            ? RetainedCharacterRuleSourceInputs.BeginNativePlayInputPreparation(() => true) : null)
        using (var imports = new FileSystemCharacterSourceDataResolver.PreparedRuleSourceImports())
        {
            Assert.IsTrue(imports.TryRestore(encoded, digest, out survivor));
            // Every changed archive is structurally valid with a fresh digest.
            // Only replay of the actual recipe/policy can reject it.
            foreach (string change in new[] { "extra-file", "missing-file", "equal-size-policy-file", "missing-inventory" })
            {
                var decoded = Decode654(encoded);
                string settings = Path.Combine(decoded.Catalog.BaseDataPath, "settings.xml");
                switch (change)
                {
                    case "extra-file":
                        decoded.Files.Add(Path.Combine(decoded.Catalog.BaseDataPath, "unobserved.xml"), "<chummer />"u8.ToArray());
                        break;
                    case "missing-file":
                        decoded.Files.Remove(settings);
                        decoded.Existence[settings] = false;
                        for (int i = 0; i < decoded.Inventories.Count; i++)
                            decoded.Inventories[i] = decoded.Inventories[i] with
                            { Entries = decoded.Inventories[i].Entries.Where(path => path != settings).ToArray() };
                        break;
                    case "equal-size-policy-file":
                        byte[] before = decoded.Files[settings];
                        string text = System.Text.Encoding.UTF8.GetString(before);
                        byte[] after = System.Text.Encoding.UTF8.GetBytes(text.Replace(
                            "<nuyenperbpwftm>2000</nuyenperbpwftm>", "<nuyenperbpwftm>3000</nuyenperbpwftm>", StringComparison.Ordinal));
                        Assert.AreEqual(before.Length, after.Length);
                        Assert.IsFalse(before.AsSpan().SequenceEqual(after));
                        decoded.Files[settings] = after;
                        break;
                    case "missing-inventory":
                        Assert.IsTrue(decoded.Inventories.Count > 0);
                        decoded.Inventories.RemoveAt(0);
                        break;
                }
                byte[] changed = decoded.Build(portable: true).Export();
                string changedDigest = Digest(changed);
                _ = RetainedCharacterRuleSourceInputs.Import(changed, changedDigest);
                Assert.IsFalse(imports.TryRestore(changed, changedDigest, out _), change);
                Assert.IsTrue(imports.TryRestore(encoded, digest, out var independent));
                CollectionAssert.AreEqual(encoded, independent!.ExportPrivateInputs());
            }
        }
        // Both template scopes have retired their own buffers. A returned capture
        // still owns independent bytes and can resolve after the live files vanish.
        Directory.Delete(fixture.Root, recursive: true);
        CollectionAssert.AreEqual(encoded, survivor!.ExportPrivateInputs());
        Assert.IsNotNull(survivor.CreateReplayResolver().TryCreateContext(fixture.Character));
        Assert.IsTrue(FileSystemCharacterSourceDataResolver.TryRestoreRuleSourceCapture(encoded, digest, out var cold));
        CollectionAssert.AreEqual(encoded, cold!.ExportPrivateInputs());
    }

}
