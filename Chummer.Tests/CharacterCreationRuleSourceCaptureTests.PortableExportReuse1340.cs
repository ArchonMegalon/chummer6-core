using System.Reflection;
using Chummer.Application.Characters;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class CharacterCreationRuleSourceCaptureTests
{
    private const BindingFlags Export1340Flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic;
    private delegate bool Export1340Reuse(ReadOnlySpan<byte> archive, string digest,
        CancellationToken cancellation, out CharacterCreationRuleSourceCapture? capture);

    private static (CharacterCreationRuleSourceCapture Capture, object? Witness) Export1340Capture(
        FileSystemCharacterSourceDataResolver source, string character, bool trusted = true)
    {
        using var operation = source.CreateOperationScope();
        var collector = (ICharacterCreationRuleSourceCapture)operation;
        using var validation = (IDisposable)typeof(FileSystemCharacterSourceDataResolver)
            .GetMethod("BeginPortableCaptureValidation", Export1340Flags)!.Invoke(null,
                [trusted ? source : null, collector])!;
        Assert.IsTrue(collector.TryCaptureRuleSources(character, out var capture));
        object?[] restore = [capture, character, default(CancellationToken), null];
        Assert.IsTrue((bool)validation.GetType().GetMethod("TryRestore", Export1340Flags)!.Invoke(validation, restore)!);
        if (trusted) Assert.AreSame(capture, restore[3]);
        else Assert.AreNotSame(capture, restore[3]);
        object? witness = validation.GetType().GetMethod("TakeExportCapture", Export1340Flags)!.Invoke(validation, null);
        Assert.IsNull(validation.GetType().GetMethod("TakeExportCapture", Export1340Flags)!.Invoke(validation, null));
        return (capture!, witness);
    }

    private static Export1340Reuse Export1340Borrow(object witness)
        => witness.GetType().GetMethod("TryReuse", Export1340Flags)!.CreateDelegate<Export1340Reuse>(witness);

    [TestMethod]
    public void PortableExport1340_factory_witness_reuses_exact_bytes_once_without_changing_import_validation()
    {
        using var fixture = new Fixture(selected: true);
        var (capture, witness) = Export1340Capture(fixture.Resolver(), fixture.Character);
        Assert.IsNotNull(witness);
        byte[] archive = capture.ExportPrivateInputs();
        var borrow = Export1340Borrow(witness);
        Assert.IsFalse(borrow(archive, "sha256:" + new string('0', 64), default, out _));
        Assert.IsTrue(borrow(archive, capture.IntegrityDigest, default, out var reused));
        Assert.AreSame(capture, reused);
        CollectionAssert.AreEqual(archive, reused!.ExportPrivateInputs());
        Assert.IsFalse(borrow(archive, capture.IntegrityDigest, default, out _));
        Assert.IsTrue(FileSystemCharacterSourceDataResolver.TryRestoreRuleSourceCapture(archive,
            capture.IntegrityDigest, out var independent));
        Assert.AreNotSame(capture, independent);
        CollectionAssert.AreEqual(archive, independent!.ExportPrivateInputs());
        var next = Export1340Capture(fixture.Resolver(), fixture.Character);
        Assert.AreNotSame(capture, next.Capture);
        Assert.IsTrue(Export1340Borrow(next.Witness!)(archive, capture.IntegrityDigest, default, out var nextReused));
        Assert.AreSame(next.Capture, nextReused);
    }

    [TestMethod]
    [DataRow("bytes")]
    [DataRow("character")]
    [DataRow("source")]
    [DataRow("policy")]
    [DataRow("private-bytes")]
    public void PortableExport1340_mismatched_inputs_cannot_borrow_factory_capture(string damage)
    {
        using var fixture = new Fixture(selected: true);
        var (capture, witness) = Export1340Capture(fixture.Resolver(), fixture.Character);
        byte[] changed = capture.ExportPrivateInputs();
        if (damage == "bytes") changed[changed.Length / 2] ^= 1;
        else if (damage == "private-bytes")
        {
            var owned = (byte[])capture.GetType().GetField("_privateInputs", Export1340Flags)!.GetValue(capture)!;
            owned[owned.Length / 2] ^= 1;
            changed = owned.ToArray(); // Equal supplied bytes must not conceal a stale digest.
        }
        else
        {
            string character = fixture.Character;
            if (damage == "character") character += " ";
            if (damage == "source") File.AppendAllText(fixture.Data("gear.xml"), "\n<!-- changed source -->\n");
            if (damage == "policy") File.WriteAllText(fixture.Data("gear.xml"), Gear(23));
            var other = Export1340Capture(fixture.Resolver(), character);
            Assert.AreNotEqual(capture.IntegrityDigest, other.Capture.IntegrityDigest);
            if (damage == "policy") Assert.AreNotEqual(capture.EffectivePolicyDigest, other.Capture.EffectivePolicyDigest);
            changed = other.Capture.ExportPrivateInputs();
        }
        var borrow = Export1340Borrow(witness!);
        Assert.IsFalse(borrow(changed, capture.IntegrityDigest, default, out _));
        Assert.IsFalse(borrow(capture.ExportPrivateInputs(), capture.IntegrityDigest, default, out _));
    }

    [TestMethod]
    public void PortableExport1340_cancellation_and_thread_boundary_refuse_borrow()
    {
        using var fixture = new Fixture();
        var (capture, witness) = Export1340Capture(fixture.Resolver(), fixture.Character);
        var borrow = Export1340Borrow(witness!);
        byte[] archive = capture.ExportPrivateInputs();
        Assert.ThrowsExactly<OperationCanceledException>(() => borrow(archive, capture.IntegrityDigest,
            new CancellationToken(true), out _));
        Assert.IsFalse(Task.Run(() => borrow(archive, capture.IntegrityDigest, default, out _)).GetAwaiter().GetResult());
    }

    [TestMethod]
    public void PortableExport1340_unknown_producer_does_not_issue_a_factory_witness()
    {
        using var fixture = new Fixture();
        var (_, witness) = Export1340Capture(fixture.Resolver(), fixture.Character, trusted: false);
        Assert.IsNull(witness);
    }
}
