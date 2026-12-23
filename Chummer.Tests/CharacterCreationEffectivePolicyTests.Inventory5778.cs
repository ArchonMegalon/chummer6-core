using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Ready5778 = Chummer.Tests.CharacterCreationFinalizationServiceTests.ReadyContext;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Inventory5778_retained_replay_preserves_cold_bytes_and_complete_observations(bool vehicles)
    {
        using var fixture = InventoryFixture5778();
        string xml = fixture.Store.Get(fixture.WorkspaceId).Value!.Document.Content;
        var source = CaptureInventory5778((ICharacterCreationRuleSourceCapture)fixture.Resolver, xml, vehicles);
        using var reads = ((FileSystemCharacterSourceDataResolver)source.CreateReplayResolver()).CreateValidatedReadScope();
        var first = CaptureInventory5778(reads, xml, vehicles);
        var replay = VerificationReads5778(reads);
        object context = InventoryContext5778(replay);
        object inventory = InventoryField5778(context, "_sourcebookInventory800")!;
        Assert.IsNotNull(inventory);
        object snapshot = InventoryField5778(context, "_sourceInputs")!;
        string footprint = InventoryFootprint5778(snapshot);
        Assert.IsTrue(InventoryDictionary5778(snapshot, "_fileExistence").Values.Cast<bool>().Any(exists => !exists));
        Assert.IsTrue(InventoryDictionary5778(snapshot, "_directoryInventories").Count > 0);

        // Retained replay must not fall through to the host, even on a warm read.
        Directory.Delete(Path.Combine(fixture.Directory, "source"), recursive: true);
        var second = CaptureInventory5778(reads, xml, vehicles);
        Assert.AreSame(replay, VerificationReads5778(reads));
        Assert.AreSame(inventory, InventoryField5778(InventoryContext5778(replay), "_sourcebookInventory800"));
        Assert.AreEqual(footprint, InventoryFootprint5778(snapshot));
        AssertInventoryCapture5778(source, first);
        AssertInventoryCapture5778(first, second);

        using var independent = ((FileSystemCharacterSourceDataResolver)source.CreateReplayResolver()).CreateValidatedReadScope();
        var cold = CaptureInventory5778(independent, xml, vehicles);
        var coldContext = InventoryContext5778(VerificationReads5778(independent));
        Assert.AreNotSame(inventory, InventoryField5778(coldContext, "_sourcebookInventory800"));
        Assert.AreEqual(footprint, InventoryFootprint5778(InventoryField5778(coldContext, "_sourceInputs")!));
        AssertInventoryCapture5778(first, cold);
    }

    [TestMethod]
    public void Inventory5778_reuse_is_bounded_by_exact_inputs_owner_and_retirement()
    {
        using var fixture = InventoryFixture5778();
        string xml = fixture.Store.Get(fixture.WorkspaceId).Value!.Document.Content;
        var source = CaptureInventory5778((ICharacterCreationRuleSourceCapture)fixture.Resolver, xml);
        var resolver = (FileSystemCharacterSourceDataResolver)source.CreateReplayResolver();
        using var reads = resolver.CreateValidatedReadScope();
        var first = CaptureInventory5778(reads, xml);
        var replay = VerificationReads5778(reads);
        object inventory = InventoryField5778(InventoryContext5778(replay), "_sourcebookInventory800")!;

        // Retained resolvers reject changed characters before verification. Capture a
        // valid alternate encoding live, then exercise the verifier's exact-input slot.
        string differentXml = xml + "\n";
        Assert.IsFalse(reads.TryCaptureSourcebookRuleSources(differentXml, out var wrongCharacter));
        Assert.IsNull(wrongCharacter);
        var changed = CaptureInventory5778((ICharacterCreationRuleSourceCapture)fixture.Resolver, differentXml);
        Assert.AreNotEqual(first.IntegrityDigest, changed.IntegrityDigest);
        Assert.AreEqual(first.EffectivePolicyDigest, changed.EffectivePolicyDigest);
        Assert.AreEqual(first.SourcebookSelection, changed.SourcebookSelection);
        VerifyInventory5778(reads, changed);
        Assert.AreSame(replay, VerificationReads5778(reads), "A miss must not grow or replace the single slot.");
        Assert.AreSame(inventory, InventoryField5778(InventoryContext5778(replay), "_sourcebookInventory800"));
        using var otherOwner = resolver.CreateValidatedReadScope();
        VerifyInventory5778(otherOwner, changed);
        Assert.AreNotSame(replay, VerificationReads5778(otherOwner));
        AssertInventoryCapture5778(first, CaptureInventory5778(reads, xml));

        reads.Dispose();
        Assert.IsNull(InventoryField5778(reads, "_sourcebookVerificationReads5778"));
        Assert.IsNull(InventoryField5778(reads, "_sourcebookVerificationPayload5778"));
        Assert.ThrowsExactly<ObjectDisposedException>(() => replay.TryCreateContext(xml));
        Assert.IsFalse(reads.TryCaptureSourcebookRuleSources(xml, out var retired));
        Assert.IsNull(retired);
        VerifyInventory5778(otherOwner, changed);
    }

    [TestMethod]
    [DataRow("bytes")]
    [DataRow("absence")]
    [DataRow("directory")]
    public void Inventory5778_warm_verification_still_checks_complete_observations(string mutation)
    {
        using var fixture = InventoryFixture5778();
        string xml = fixture.Store.Get(fixture.WorkspaceId).Value!.Document.Content;
        var source = CaptureInventory5778((ICharacterCreationRuleSourceCapture)fixture.Resolver, xml);
        using var reads = ((FileSystemCharacterSourceDataResolver)source.CreateReplayResolver()).CreateValidatedReadScope();
        _ = CaptureInventory5778(reads, xml);
        var replay = VerificationReads5778(reads);
        object snapshot = InventoryField5778(InventoryContext5778(replay), "_sourceInputs")!;

        // Fault injection changes only the detached replay observation. Cached parsed
        // inventory/authority and the caller's original immutable inputs stay intact.
        if (mutation == "bytes")
        {
            var bytes = InventoryDictionary5778(snapshot, "_bytes");
            string path = bytes.Keys.Cast<string>().First(path => Path.GetFileName(path) == "books.xml");
            bytes[path] = ((byte[])bytes[path]!).Append((byte)'\n').ToArray();
        }
        else if (mutation == "absence")
        {
            var existence = InventoryDictionary5778(snapshot, "_fileExistence");
            string path = existence.Keys.Cast<string>().First(path => !(bool)existence[path]!);
            existence[path] = true;
        }
        else
        {
            var inventories = InventoryDictionary5778(snapshot, "_directoryInventories");
            string[] entries = inventories.Values.Cast<object>()
                .Select(value => (string[])value.GetType().GetProperty("Entries")!.GetValue(value)!)
                .First(entries => entries.Length > 0);
            entries[0] += ".missing5778";
        }

        Assert.IsFalse(reads.TryCaptureSourcebookRuleSources(xml, out var rejected));
        Assert.IsNull(rejected);
        Assert.AreSame(replay, VerificationReads5778(reads), "A failed replay cannot be replaced with a fresh success.");
    }

    [TestMethod]
    [DataRow("bytes")]
    [DataRow("absence")]
    [DataRow("directory")]
    public void Inventory5778_live_capture_keeps_drift_poisoned_after_restoration(string mutation)
    {
        using var fixture = InventoryFixture5778();
        string xml = fixture.Store.Get(fixture.WorkspaceId).Value!.Document.Content;
        using var reads = ((FileSystemCharacterSourceDataResolver)fixture.Resolver).CreateValidatedReadScope();
        _ = CaptureInventory5778(reads, xml);
        Assert.IsNull(InventoryField5778(reads, "_sourcebookVerificationReads5778"));
        object snapshot = InventoryField5778(InventoryContext5778(reads), "_sourceInputs")!;
        Action restore;
        if (mutation == "bytes")
        {
            string path = Path.Combine(fixture.Directory, "source", "data", "books.xml");
            byte[] original = File.ReadAllBytes(path);
            File.AppendAllText(path, "\n<!-- inventory5778 drift -->");
            restore = () => File.WriteAllBytes(path, original);
        }
        else if (mutation == "absence")
        {
            var existence = InventoryDictionary5778(snapshot, "_fileExistence");
            string path = existence.Keys.Cast<string>().First(path => !(bool)existence[path]!
                && Directory.Exists(Path.GetDirectoryName(path)));
            File.WriteAllText(path, "<chummer />");
            restore = () => File.Delete(path);
        }
        else
        {
            string path = Path.Combine(fixture.Directory, "source", "customdata", "inventory5778", "custom_added_gear.xml");
            Assert.IsFalse(File.Exists(path));
            File.WriteAllText(path, "<chummer><gears /></chummer>");
            restore = () => File.Delete(path);
        }
        try
        {
            Assert.IsFalse(reads.TryCaptureSourcebookRuleSources(xml, out var drifted));
            Assert.IsNull(drifted);
        }
        finally { restore(); }
        Assert.IsFalse(reads.TryCaptureSourcebookRuleSources(xml, out var restored));
        Assert.IsNull(restored);
        Assert.IsNull(InventoryField5778(reads, "_sourcebookVerificationReads5778"));
    }

    private static Ready5778 InventoryFixture5778()
        => Ready5778.Create(includeGearReview: true,
            beforeDrafts: character => character.Add(new XElement("customdatadirectorynames",
                new XElement("directoryname", "inventory5778"))),
            prepareSource: root =>
            {
                SelectBooks800(root, "core");
                string custom = Path.Combine(root, "customdata", "inventory5778");
                Directory.CreateDirectory(custom);
                File.WriteAllText(Path.Combine(custom, "custom_gear.xml"), "<chummer><gears /></chummer>");
                EditProfile800(root, profile =>
                {
                    profile.SetElementValue("customdatadirectorynames", null);
                    profile.Add(new XElement("customdatadirectorynames", new XElement("customdatadirectoryname",
                        new XElement("directoryname", "inventory5778"), new XElement("order", 0), new XElement("enabled", "True"))));
                });
            });

    private static CharacterCreationRuleSourceCapture CaptureInventory5778(ICharacterCreationRuleSourceCapture source,
        string xml, bool vehicles = false)
    {
        CharacterCreationRuleSourceCapture? capture;
        bool success = vehicles ? source.TryCaptureVehicleCompletionRuleSources(xml, out capture)
            : source.TryCaptureSourcebookRuleSources(xml, out capture);
        Assert.IsTrue(success);
        Assert.IsNotNull(capture);
        return capture!;
    }

    private static void AssertInventoryCapture5778(CharacterCreationRuleSourceCapture expected, CharacterCreationRuleSourceCapture actual)
    {
        CollectionAssert.AreEqual(expected.ExportPrivateInputs(), actual.ExportPrivateInputs());
        Assert.AreEqual(expected.IntegrityDigest, actual.IntegrityDigest);
        Assert.AreEqual(expected.EffectivePolicyDigest, actual.EffectivePolicyDigest);
        Assert.AreEqual(expected.SourcebookSelection, actual.SourcebookSelection);
    }

    private static void VerifyInventory5778(FileSystemCharacterSourceDataResolver.ValidatedReadScope reads,
        CharacterCreationRuleSourceCapture expected)
    {
        var inputs = FileSystemCharacterSourceDataResolver.ImportCaptureInputs(expected.ExportPrivateInputs(), expected.IntegrityDigest);
        Assert.IsTrue(reads.TryVerifySourcebookInputs5778(inputs, out var authority, out var payload));
        Assert.AreEqual(expected.SourcebookSelection, authority);
        Assert.IsNotNull(payload);
        CollectionAssert.AreEqual(inputs.Export(), payload);
    }

    private static object? InventoryField5778(object owner, string name)
    {
        var field = owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.IsNotNull(field, name);
        return field!.GetValue(owner);
    }

    private static IDictionary InventoryDictionary5778(object owner, string name)
        => (IDictionary)InventoryField5778(owner, name)!;

    private static object InventoryContext5778(FileSystemCharacterSourceDataResolver.ValidatedReadScope reads)
        => InventoryDictionary5778(reads, "_contexts").Values.Cast<object>().Single();

    private static FileSystemCharacterSourceDataResolver.ValidatedReadScope VerificationReads5778(
        FileSystemCharacterSourceDataResolver.ValidatedReadScope reads)
    {
        var replay = InventoryField5778(reads, "_sourcebookVerificationReads5778");
        Assert.IsNotNull(replay);
        return (FileSystemCharacterSourceDataResolver.ValidatedReadScope)replay!;
    }

    private static string InventoryFootprint5778(object snapshot)
        => string.Join("\n", new[] { "_bytes", "_fileExistence", "_directoryInventories" }.SelectMany(name =>
        {
            var values = InventoryDictionary5778(snapshot, name);
            return values.Keys.Cast<object>().Select(key => name + ":" + JsonSerializer.Serialize(key, key.GetType())
                + ":" + JsonSerializer.Serialize(values[key], values[key]!.GetType())).Order(StringComparer.Ordinal);
        }));
}
