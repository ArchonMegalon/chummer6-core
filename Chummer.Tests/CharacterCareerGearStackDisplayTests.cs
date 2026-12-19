using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class CharacterCareerGearStackDisplayTests
{
    private static readonly Guid GearId = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid ChildId = Guid.Parse("22222222-2222-4222-8222-222222222222");
    private const string Name = "Micro-Transceiver";

    [TestMethod]
    [DataRow("", "")]
    [DataRow("<qty>1</qty>", "")]
    [DataRow("<qty>1.00</qty>", "")]
    [DataRow("<qty>2</qty>", " (×2)")]
    [DataRow("<qty> 002.00 </qty>", " (×2)")]
    [DataRow("<qty>2.50</qty>", " (×2.5)")]
    [DataRow("<qty>0.125</qty>", " (×0.125)")]
    [DataRow("<qty>0.0000000000000000000000000001</qty>", " (×0.0000000000000000000000000001)")]
    [DataRow("<qty>1000000</qty>", " (×1000000)")]
    [DataRow("<qty>1000001</qty>", "")]
    [DataRow("<qty>0</qty>", "")]
    [DataRow("<qty>-2</qty>", "")]
    [DataRow("<qty>NaN</qty>", "")]
    [DataRow("<qty>2,5</qty>", "")]
    [DataRow("<qty>1,000</qty>", "")]
    [DataRow("<qty>2e0</qty>", "")]
    [DataRow("<qty/>", "")]
    [DataRow("<qty>2</qty><qty>2</qty>", "")]
    [DataRow("<qty>2</qty><qty>3</qty>", "")]
    [DataRow("<qty unit='items'>2</qty>", "")]
    [DataRow("<qty><value>2</value></qty>", "")]
    [DataRow("<qty>2.00000000000000000000000000001</qty>", "")]
    [DataRow("<qty>1.99999999999999999999999999999</qty>", "")]
    [DataRow("<qty>999999999999999999999999999999</qty>", "")]
    public void Both_display_projections_show_only_exact_unambiguous_saved_amounts(string quantity, string suffix)
    {
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            string xml = Fixture(quantity);
            var canonical = CharacterGearEquipmentCapture.ProjectAll(xml);
            var display = CharacterGearEquipmentCapture.ProjectAllForDisplay(xml);
            Assert.AreEqual(Name, canonical.Single().DisplayPath);
            Assert.IsTrue(CharacterCareerGearEquipmentTransaction.Same(canonical,
                CharacterGearEquipmentCapture.ProjectValue(xml, GearId)), "Older value captures must retain their original labels.");
            Assert.AreEqual(Name + suffix, display.Single().LabelFor(display.Single().DisplayPath));
            Assert.IsTrue(CharacterCareerGearEquipmentTransaction.Same(canonical.Single(),
                display.Single()), "Identity, revision and equip authority must remain unchanged.");

            var canonicalLoadout = CharacterCareerLoadoutTransaction.Capture(xml, null, canonical).Inventory.Single();
            var displayLoadout = CharacterCareerLoadoutTransaction.Capture(xml, null, display).Inventory.Single();
            Assert.AreEqual(Name, canonicalLoadout.DisplayPath);
            Assert.AreEqual(Name + suffix, displayLoadout.Gear!.LabelFor(displayLoadout.DisplayPath));
            Assert.IsTrue(CharacterCareerGearEquipmentTransaction.Same(canonicalLoadout,
                displayLoadout),
                "Loadout identity, fingerprint and equipped state must remain unchanged.");
        }
        finally { CultureInfo.CurrentCulture = culture; }
    }

    [TestMethod]
    public void Nested_labels_keep_distinct_saved_identities_and_non_gear_names()
    {
        string xml = Fixture("<qty>2</qty>", $"""
            <children><gear><guid>{ChildId:D}</guid><name>{Name}</name><qty>3</qty>
            <equipped>True</equipped><parentid>{GearId:D}</parentid></gear></children>
            """).Replace("</character>", $"""
            <armors><armor><guid>33333333-3333-4333-8333-333333333333</guid>
            <name>Armor</name><qty>2</qty><equipped>False</equipped></armor></armors></character>
            """);
        var canonical = CharacterGearEquipmentCapture.ProjectAll(xml);
        var display = CharacterGearEquipmentCapture.ProjectAllForDisplay(xml);
        Assert.AreEqual($"{Name} > {Name} (×3)", display[1].LabelFor(display[1].DisplayPath));
        CollectionAssert.AreEqual(new[] { GearId, ChildId }, display[1].Identity.GearPath.ToArray());
        Assert.IsTrue(CharacterGearEquipmentRules.IdentityEquals(canonical[1].Identity, display[1].Identity));
        Assert.AreEqual(canonical[1].Revision, display[1].Revision);
        Assert.IsFalse(display[1].CanChangeEquip);
        var loadout = CharacterCareerLoadoutTransaction.Capture(xml, null, display);
        var child = loadout.Inventory.Single(n => n.Gear?.Identity.GearPath.Count == 2);
        Assert.AreEqual($"{Name} / {Name} (×3)", child.Gear!.LabelFor(child.DisplayPath));
        Assert.AreEqual("Armor", loadout.Inventory.Single(n => n.ArmorId is not null).DisplayPath);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Original_commands_and_receipts_keep_exact_materialization_and_whole_stack_actions(bool loadout)
    {
        string xml = Fixture("<qty>2</qty>");
        Assert.IsTrue(CharacterGearEquipmentRules.TryCreateState(new([GearId]), true, false, false,
            Name, true, out var originalState));
        var canonical = CharacterGearEquipmentCapture.ProjectAll(xml);
        var item = CharacterCareerLoadoutTransaction.Capture(xml, null, canonical).Inventory.Single().Item;
        var preset = new CharacterCareerLoadoutPreset(Guid.NewGuid(), "Before run", [item with { Equipped = false }]);
        var document = new WorkspaceDocument(xml, "sr5");
        document = document with { State = document.State with { AuxiliaryState = document.AuxiliaryState with
            { CharacterCareerLoadoutPresets = [preset] } } };
        var saved = new WorkspaceStoredDocument(new("gear-stack-display"), document, 1, 1, DateTimeOffset.UnixEpoch)
            { LocalHistory = new(Guid.NewGuid().ToString("N"), 0, null) };
        var owner = OwnerScope.LocalSingleUser;
        var binding = new CharacterCareerGearEquipmentBinding(owner.NormalizedValue, true, saved.Id, 1, 1,
            OriginalSourceDigest(document), document.AuxiliaryStateDigest,
            new string('a', 64), new string('b', 64), saved.LocalHistory.IncarnationId, Guid.NewGuid().ToString("N"));
        var catalog = new CharacterCareerGearEquipmentCatalog(binding, canonical)
            { Loadouts = CharacterCareerLoadoutTransaction.Capture(xml, [preset], canonical) };
        var selection = new CharacterCareerLoadoutSelection(CharacterCareerLoadoutAction.Apply, preset.Id);
        var request = new CharacterCareerGearEquipmentRequest(saved.Id, Guid.NewGuid(),
            loadout ? new([]) : originalState.Identity, loadout ? "" : originalState.Revision, false,
            Loadout: loadout ? selection : null);
        var oldPlan = new CharacterCareerLoadoutPlan(selection, [preset], [preset],
            [new(new(item, Name, true, null, originalState), false)]);
        var original = new CharacterCareerGearEquipmentCommand(request, binding, loadout ? null : originalState,
            true, Loadout: loadout ? oldPlan : null);
        // A pre-change command has the original unsuffixed labels, including nested Gear state.
        string originalJson = JsonSerializer.Serialize(original);
        var pending = CharacterCareerGearEquipmentTransaction.Seal(original, CharacterCareerGearEquipmentOutcome.Pending, 1);
        Assert.IsTrue(CharacterCareerGearEquipmentTransaction.IsCoherent(pending));
        Assert.IsTrue(CharacterCareerGearEquipmentTransaction.TryPlan(catalog, request, out var planned));
        Assert.AreEqual(originalJson, JsonSerializer.Serialize(planned! with { ExplicitlyConfirmed = true }));
        Assert.AreEqual(pending.CommandDigest, CharacterCareerGearEquipmentTransaction.CommandDigest(planned! with { ExplicitlyConfirmed = true }));
        Assert.AreEqual(pending.ReceiptDigest, CharacterCareerGearEquipmentTransaction.Seal(
            planned! with { ExplicitlyConfirmed = true }, CharacterCareerGearEquipmentOutcome.Pending, 1).ReceiptDigest);

        var display = CharacterGearEquipmentCapture.ProjectAllForDisplay(xml);
        var displayCatalog = catalog with { Nodes = display,
            Loadouts = CharacterCareerLoadoutTransaction.Capture(xml, [preset], display) };
        Assert.IsTrue(CharacterCareerGearEquipmentTransaction.TryPlan(displayCatalog, request, out var decorated));
        Assert.AreEqual(originalJson, JsonSerializer.Serialize(decorated! with { ExplicitlyConfirmed = true }));
        Assert.IsTrue(CharacterCareerGearEquipmentTransaction.Same(planned, decorated));
        var forged = loadout
            ? original with { Loadout = oldPlan with { Changes = [new(oldPlan.Changes[0].Before with { DisplayPath = "Other" }, false)] } }
            : original with { Before = originalState with { DisplayPath = "Other" } };
        Assert.IsFalse(CharacterCareerGearEquipmentTransaction.TryBuild(saved, catalog,
            forged, out _, out _), "Changing the original name must still invalidate the command.");
        Assert.IsTrue(CharacterCareerGearEquipmentTransaction.TryBuild(saved, catalog,
            JsonSerializer.Deserialize<CharacterCareerGearEquipmentCommand>(originalJson)!, out var replacement, out var receipt));
        var updated = XDocument.Parse(replacement!.Content).Root!.Element("gears")!.Elements("gear").Single();
        Assert.AreEqual(GearId.ToString("D"), updated.Element("guid")!.Value);
        Assert.AreEqual("2", updated.Element("qty")!.Value);
        Assert.AreEqual("False", updated.Element("equipped")!.Value);
        updated.Element("equipped")!.Value = "True";
        Assert.IsTrue(XNode.DeepEquals(XDocument.Parse(xml).Root, updated.Document!.Root));
        Assert.AreEqual(binding.SourceDigest, OriginalSourceDigest(saved.Document));
        Assert.AreEqual(originalJson, JsonSerializer.Serialize(receipt!.Command));
        Assert.IsTrue(CharacterCareerGearEquipmentTransaction.IsCoherent(receipt));
        var committed = saved with { Document = replacement, ContentRevision = 2, SavedRevision = 2 };
        Assert.AreEqual(CharacterCareerGearEquipmentOutcome.Recorded, CharacterCareerGearEquipmentTransaction.Lookup(
            owner, committed, request.OperationId, pending.CommandDigest).Outcome);
    }

    [TestMethod]
    public void Display_capture_retains_saved_state_validation()
    {
        string xml = Fixture("<qty>2</qty>").Replace("<equipped>True</equipped>", "<equipped>maybe</equipped>");
        Assert.ThrowsExactly<InvalidOperationException>(() => CharacterGearEquipmentCapture.ProjectAllForDisplay(xml));
        string valid = Fixture("<qty>2</qty>");
        Assert.ThrowsExactly<InvalidOperationException>(() => CharacterCareerLoadoutTransaction.Capture(
            valid, null, []));
    }

    // Freeze the pre-change source binding used by the original-command fixture.
    private static string OriginalSourceDigest(WorkspaceDocument document)
        => CharacterCareerGearEquipmentTransaction.Hash(JsonSerializer.Serialize(new
        {
            document.Format, document.RulesetId, document.SchemaVersion, document.PayloadKind,
            PayloadDigest = CharacterCareerGearEquipmentTransaction.Hash(document.Content)
        }));

    private static string Fixture(string quantity, string children = "") => $"""
        <character><created>True</created><gears><gear><guid>{GearId:D}</guid>
        <name>{Name}</name>{quantity}<equipped>True</equipped>{children}</gear></gears></character>
        """;
}
