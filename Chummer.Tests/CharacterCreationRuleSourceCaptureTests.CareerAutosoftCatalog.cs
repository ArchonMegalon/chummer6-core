using System.Xml.Linq;
using System.Reflection;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class CharacterCreationRuleSourceCaptureTests
{
    private static CharacterCareerGearPurchaseCatalogRow AutosoftCatalogRow(
        CharacterCareerGearPurchaseSource source, string settings, CharacterCareerGearPurchaseBinding binding)
        => (CharacterCareerGearPurchaseCatalogRow)typeof(CharacterCreationLegacySourceProjector)
            .GetMethod("DescribeCareerGearPurchaseSource", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [source, settings, binding])!;

    [TestMethod]
    public void CareerAutosoftCatalog_unobserved_model_keeps_ordinary_gear_and_never_uses_ambient_input()
    {
        using var fixture = new Fixture();
        const string modelId = "9d81218f-ee70-4304-9a09-ac865d84b8e0";
        var gear = XDocument.Parse(Gear(125));
        gear.Root!.Element("gears")!.Add(XElement.Parse($"""
            <gear><id>{modelId}</id><name>[Model] Maneuvering Autosoft</name>
            <category>Autosofts</category><rating>4</rating><source>SR5</source><page>270</page>
            <cost>Rating * 750</cost><avail>Rating * 2</avail><bonus>
            <selecttext xml="vehicles.xml" xpath="/chummer/vehicles/vehicle" allowedit="True"/>
            </bonus></gear>
            """));
        File.WriteAllText(fixture.Data("gear.xml"), gear.ToString());
        Assert.IsTrue(fixture.Resolver().TryCaptureRuleSources(fixture.Character, out var capture));
        byte[] archive = capture!.ExportPrivateInputs();
        var inputs = RetainedCharacterRuleSourceInputs.Import(archive, capture.IntegrityDigest);
        Assert.IsFalse(inputs.HasDeclaredFile(fixture.Data("vehicles.xml")));
        var knownAbsent = new RetainedCharacterRuleSourceInputs(fixture.Catalog.Value, fixture.Character,
            capture.EffectivePolicyDigest, ProfileId, [], new Dictionary<string, byte[]>(),
            new Dictionary<string, bool> { [fixture.Data("vehicles.xml")] = false }, []);
        Assert.IsTrue(knownAbsent.HasDeclaredFile(fixture.Data("vehicles.xml")));
        Assert.IsFalse(knownAbsent.FileExists(fixture.Data("vehicles.xml")));
        // A later ambient file cannot complete this archive or supply an absent choice.
        File.WriteAllText(fixture.Data("vehicles.xml"), """
            <chummer><vehicles><vehicle><id>60000000-0000-0000-0000-000000000001</id>
            <name>Ambient model</name><source>SR5</source></vehicle></vehicles></chummer>
            """);
        var replay = capture.CreateReplayResolver().TryCreateContext(fixture.Character)!;
        Assert.IsFalse(replay.TryResolveCareerAutosoftChoices(CharacterCareerGearPurchaseAutosoftKind.Model, out var choices));
        Assert.IsNull(choices);
        Assert.IsTrue(replay.TryResolveCareerGearPurchaseCatalog(out var catalog));
        Assert.IsTrue(replay.TryResolveCareerSettingsProfile(out var settings, out _));
        var binding = new CharacterCareerGearPurchaseBinding("local-single-user", new("frozen-model-catalog"),
            1, new string('a', 64), new string('b', 64), new string('c', 64), new string('d', 64));
        var ordinary = AutosoftCatalogRow(
            catalog.Single(row => row.SourceId == Guid.Parse(GearId)), settings, binding);
        Assert.IsTrue(ordinary.Supported);
        Assert.IsNotNull(ordinary.Selection);
        var source = (CharacterCareerGearPurchaseSource)typeof(CharacterCreationLegacySourceProjector)
            .GetMethod("BindCareerAutosoftSource", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [catalog.Single(row => row.SourceId == Guid.Parse(modelId)), replay, fixture.Character])!;
        Assert.IsNull(source.Autosoft);
        var blocked = AutosoftCatalogRow(source, settings, binding);
        Assert.IsFalse(blocked.Supported);
        Assert.IsNull(blocked.Selection);
        CollectionAssert.AreEqual(new[] { "gear_autosoft_choices_unavailable" }, blocked.Blockers.ToArray());
        // Optional probing must not add an observation or alter the frozen capture.
        Assert.IsFalse(inputs.HasDeclaredFile(fixture.Data("vehicles.xml")));
        CollectionAssert.AreEqual(archive, capture.ExportPrivateInputs());
    }
}
