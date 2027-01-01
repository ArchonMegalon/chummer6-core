#nullable enable annotations
using System;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public partial class WorkspaceServiceTests
{
    [DataTestMethod]
    [DataRow(false, false, true)]
    [DataRow(false, true, true)]
    [DataRow(true, false, true)]
    [DataRow(true, true, true)]
    [DataRow(false, false, false)]
    [DataRow(false, true, false)]
    [DataRow(true, false, false)]
    [DataRow(true, true, false)]
    public void Hlo_populated_sections_survive_save_download_and_fresh_reopen(bool disk, bool scoped, bool withLimits)
    {
        string source = withLimits ? HeroLabShadowrunImporterTests.PopulatedOnlineJson
            : HeroLabShadowrunImporterTests.PopulatedOnlineJson.Replace(
                "\"minimum\":1,\"naturalMaximum\":6,\"augmentedMaximum\":10,", "", StringComparison.Ordinal);
        CultureInfo original = CultureInfo.CurrentCulture;
        try
        {
            WithPreservationStore(disk, (store, reopen) =>
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-AT");
                OwnerScope owner = PreservationOwner(scoped);
                WorkspaceService service = CreatePortableRoundTripService(store);
                WorkspaceImportResult imported = service.Import(owner,
                    new(source, "sr6", WorkspaceDocumentFormat.Json));
                AssertHloPopulatedSections(service, owner, imported.Id, source, withLimits);
                string xml = service.GetWorkspace(owner, imported.Id).Value!.Document.Content;
                Assert.IsTrue(service.Save(owner, imported.Id, imported.ContentRevision).Success);

                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
                WorkspaceService restarted = CreatePortableRoundTripService(reopen());
                AssertHloPopulatedSections(restarted, owner, imported.Id, source, withLimits);
                Assert.IsTrue(restarted.Validate(owner, imported.Id)!.IsValid);
                var result = restarted.Download(owner, imported.Id);
                Assert.IsTrue(result.Success);
                WorkspaceDownloadReceipt download = result.Value!;
                Assert.AreEqual(WorkspaceDocumentFormat.NativeXml, download.Format);
                StringAssert.EndsWith(download.FileName, ".chum6");
                string downloaded = Encoding.UTF8.GetString(Convert.FromBase64String(download.ContentBase64));
                Assert.AreEqual(xml, downloaded);
                WorkspaceService receiver = CreatePortableRoundTripService();
                WorkspaceImportResult received = receiver.Import(owner, new(downloaded, null, download.Format));
                AssertHloPopulatedSections(receiver, owner, received.Id, source, withLimits);
                Assert.IsTrue(receiver.Validate(owner, received.Id)!.IsValid);
                Assert.IsTrue(receiver.Save(owner, received.Id, received.ContentRevision).Success);
                Assert.AreEqual(xml, receiver.GetWorkspace(owner, received.Id).Value!.Document.Content);
            });
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [DataTestMethod]
    [DataRow("\"totalValue\":3", "\"totalValue\":5", "skill")]
    [DataRow("\"compset\":\"skill\"", "\"compset\":\"skill\",\"isKnowledge\":{}", "isKnowledge")]
    [DataRow("\"wireless\":true", "\"wireless\":[]", "wireless")]
    [DataRow("\"totalValue\":4", "\"totalValue\":4,\"total_value\":4", "duplicate")]
    [DataRow("\"quantity\":2", "\"quantity\":2,\"qty\":3", "duplicate")]
    [DataRow("\"minimum\":1,", "", "partial limits")]
    [DataRow("\"totalValue\":4", "\"totalValue\":11", "inconsistent limits")]
    [DataRow("\"role\":\"Fixer\"", "\"role\":\"Fixer\",\"type\":\"Enemy\"", "classification")]
    [DataRow("\"compset\":\"weapon\"", "\"compset\":\"spell\"", "conflicting item classification")]
    [DataRow("\"compset\":\"weapon\"", "\"compset\":\"gear\"", "conflicting item classification")]
    [DataRow("\"wp_pistol\":{", "\"wp_pistol\":{\"name\":\"Pistol\",\"compset\":\"weapon\"},\"wp_pistol\":{", "duplicate item identity")]
    [DataRow("\"name\":\"Pistol\"", "\"name\":\"Pistol\",\"item_id\":\"gr_medkit\"", "duplicate item identity")]
    public void Hlo_lossy_section_refusal_does_not_replace_a_saved_workspace(string original, string replacement, string diagnostic)
    {
        WithPreservationStore(true, (store, reopen) =>
        {
            WorkspaceService service = CreatePortableRoundTripService(store);
            WorkspaceImportResult imported = service.Import(new(
                HeroLabShadowrunImporterTests.PopulatedOnlineJson, "sr6", WorkspaceDocumentFormat.Json));
            Assert.IsTrue(service.Save(imported.Id, imported.ContentRevision).Success);
            var before = service.GetWorkspace(imported.Id).Value!;
            string json = HeroLabShadowrunImporterTests.PopulatedOnlineJson.Replace(
                original, replacement, StringComparison.Ordinal);
            var error = Assert.ThrowsExactly<InvalidOperationException>(() =>
                service.Import(new(json, "sr6", WorkspaceDocumentFormat.Json)));
            StringAssert.Contains(error.Message, diagnostic);
            StringAssert.Contains(error.Message, "Keep the original");
            WorkspaceService restarted = CreatePortableRoundTripService(reopen());
            Assert.AreEqual(1, restarted.List().Count);
            Assert.AreEqual(before, restarted.GetWorkspace(imported.Id).Value!);
        });
    }

    private static void AssertHloPopulatedSections(WorkspaceService service, OwnerScope owner, CharacterWorkspaceId id, string source, bool withLimits)
    {
        var attributes = (CharacterAttributesSection)service.GetSection(owner, id, "attributes")!;
        Assert.AreEqual(4, attributes.Attributes.Single().TotalValue);
        Assert.AreEqual("BOD", attributes.Attributes.Single().Name);
        var skills = service.GetSkills(owner, id)!;
        Assert.AreEqual("Athletics", skills.Skills.Single().Name);
        Assert.AreEqual(3, skills.Skills.Single().Sr6!.Rating);
        var contacts = (CharacterContactsSection)service.GetSection(owner, id, "contacts")!;
        Assert.AreEqual("Mara & Co", contacts.Contacts.Single().Name);
        Assert.AreEqual(4, contacts.Contacts.Single().Connection);
        Assert.AreEqual(2, contacts.Contacts.Single().Loyalty);
        var inventory = (CharacterInventorySection)service.GetSection(owner, id, "inventory")!;
        Assert.AreEqual("Medkit", inventory.GearNames.Single());
        Assert.AreEqual("Pistol", inventory.WeaponNames.Single());
        Assert.AreEqual("Coat", inventory.ArmorNames.Single());
        Assert.AreEqual("Cybereyes", inventory.CyberwareNames.Single());
        Assert.AreEqual("Bike", inventory.VehicleNames.Single());
        var gear = (CharacterGearSection)service.GetSection(owner, id, "gear")!;
        Assert.AreEqual("2", gear.Gear.Single().Quantity);
        Assert.AreEqual("3", gear.Gear.Single().Rating);
        XElement root = XElement.Parse(service.GetWorkspace(owner, id).Value!.Document.Content);
        XElement attribute = root.Element("attributes")!.Element("attribute")!;
        Assert.AreEqual(withLimits ? "1" : null, attribute.Element("metatypemin")?.Value);
        Assert.AreEqual(withLimits ? "6" : null, attribute.Element("metatypemax")?.Value);
        Assert.AreEqual(withLimits ? "10" : null, attribute.Element("metatypeaugmax")?.Value);
        Assert.AreEqual("Contact", root.Element("contacts")!.Element("contact")!.Element("type")!.Value);
        Assert.AreEqual("3400.50", root.Element("nuyen")!.Value);
        Assert.AreEqual(source,
            root.Element("herolabsource")!.Element("originaljson")!.Value);
    }
}
