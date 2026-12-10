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
}
