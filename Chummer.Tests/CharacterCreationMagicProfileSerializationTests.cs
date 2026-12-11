using System.Xml.Linq;
using Chummer.Contracts.Characters;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class CharacterCreationMagicProfileSerializationTests
{
    [TestMethod]
    public void Profile_magic_projection_preserves_talent_payloads_and_metatype_source_digests()
    {
        string digest = CharacterCreationMagicResonanceDigest.ComputeUtf8("profile-serialization");
        string[] talents =
        [
            "<talent><name>One &amp; two</name><!--retained--><value>Mundane</value></talent>",
            "<talent xmlns:x='urn:first'><name><![CDATA[One < two]]></name><value>Mundane</value><x:extra>v</x:extra></talent>",
            "<talent xmlns:x='urn:second'><name xml:space='preserve'> a\r\nb </name><value>Mundane</value><x:extra /></talent>",
            "<talent><name>Again</name><value>Mundane</value></talent>"
        ];
        var options = talents.Select((xml, i) => new CharacterCreationPriorityTalentOptionProjection(
            "talent-" + i, "Talent " + i, "Mundane", 0, 0, 0, 0, [], digest, true, [], ["priority"])
            { RawTalentNode = xml }).ToArray();
        var prerequisite = CharacterCreationPrerequisiteAuthority.Unavailable with
        {
            Options = [new(CharacterCreationPriorityCategoryIds.Talent, "Talent", "A",
                "00000000-0000-0000-0000-000000000001", "A", 0, null, digest, ["priority"])
                { TalentOptions = options }]
        };
        var metatypes = talents.Select((_, i) => new XElement("metatype",
            new XAttribute(XNamespace.Xml + "space", "preserve"),
            new XElement("id", new Guid(i + 1, 0, 0, new byte[8]).ToString("D")),
            new XElement("name", "Metatype " + i), new XElement("category", "Metahuman"),
            new XComment(" retained "), new XElement("extra", new XCData("a < b\r\nc")))).ToArray();
        string[] originalRows = metatypes.Select(row => row.ToString(SaveOptions.DisableFormatting)).ToArray();
        var projected = CharacterCreationMagicResonanceAuthorityProjector.Project(metatypes, [], [], [], [], [], [], [],
            new("profile", prerequisite, digest, digest, digest, digest, digest, digest, digest, digest, digest,
                digest, ["SR5"], ["source"], []));

        for (int i = 0; i < options.Length; i++)
        {
            var actual = projected.Talents.Single(t => t.Identity.TalentSelectionId == options[i].SelectionId);
            string expected = XElement.Parse(talents[i], LoadOptions.None).ToString(SaveOptions.DisableFormatting);
            Assert.AreEqual(expected, actual.CanonicalSourceXml);
            Assert.AreEqual(CharacterCreationMagicResonanceDigest.ComputeUtf8(expected), actual.CanonicalSourceXmlDigest);
            Assert.AreEqual(talents[i], options[i].RawTalentNode);
        }
        for (int i = 0; i < metatypes.Length; i++)
        {
            string id = metatypes[i].Element("id")!.Value;
            var actual = projected.Metatypes.Single(m => m.MetatypeSourceId == id);
            Assert.AreEqual(CharacterCreationMagicResonanceDigest.ComputeSourceNodeDigest(
                "metatype", digest, id, originalRows[i]), actual.SourceNodeDigest);
            Assert.AreEqual(originalRows[i], metatypes[i].ToString(SaveOptions.DisableFormatting));
        }
    }
}
