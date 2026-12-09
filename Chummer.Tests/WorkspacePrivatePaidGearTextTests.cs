using System.Reflection;
using System.Text.Json;
using Chummer.Contracts.Characters;
using Chummer.Infrastructure.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class WorkspacePrivatePaidGearTextTests
{
    private const string Id = "0949997a-acb7-49d9-9905-5ae2cd35626f";
    private static readonly string Digest = "sha256:" + new string('a', 64);
    private const string Xml = "<gear><id>" + Id + "</id><name>[Weapon] Targeting Autosoft</name>"
        + "<bonus><selecttext xml=\"weapons.xml\" xpath=\"/chummer/weapons/weapon[type = 'Ranged']\" allowedit=\"True\" /></bonus></gear>";
    private static CharacterCareerGearPurchaseSource Source() => new(Guid.Parse(Id),
        "[Weapon] Targeting Autosoft", "SR5", Xml, Digest, Digest, Digest);

    private static void Validate(object model)
    {
        var method = typeof(WorkspacePrivateRuleSourceClosure).GetMethod("ValidatePrivateText",
            BindingFlags.Static | BindingFlags.NonPublic)!;
        try { method.Invoke(null, [JsonSerializer.SerializeToUtf8Bytes(model), null, model]); }
        catch (TargetInvocationException error) { throw error.InnerException!; }
    }

    [TestMethod]
    public void Typed_paid_gear_source_accepts_catalog_xpath()
    {
        Validate(Source());
        Validate(Source() with { CatalogDigest = new string('a', 64) });
    }

    [TestMethod]
    [DataRow("untyped")]
    [DataRow("wrong-id")]
    [DataRow("duplicate-id")]
    [DataRow("empty-id")]
    [DataRow("bad-digest")]
    [DataRow("foreign-namespace")]
    [DataRow("path-in-notes")]
    [DataRow("path-in-comment")]
    [DataRow("path-in-selection-file")]
    [DataRow("external-xpath")]
    public void Paid_source_scope_does_not_authorize_untyped_or_unsafe_text(string damage)
    {
        var source = Source();
        object changed = damage switch
        {
            "untyped" => JsonSerializer.SerializeToElement(source),
            "wrong-id" => source with { SourceId = Guid.NewGuid() },
            "duplicate-id" => source with { SourceXml = Xml.Replace("</id>", "</id><id>" + Id + "</id>") },
            "empty-id" => source with { SourceId = Guid.Empty },
            "bad-digest" => source with { CatalogDigest = "invalid" },
            "foreign-namespace" => source with { SourceXml = Xml.Replace("<gear>", "<gear xmlns=\"foreign\">") },
            "path-in-notes" => source with { SourceXml = Xml.Replace("</gear>", "<notes>/private/secret</notes></gear>") },
            "path-in-comment" => source with { SourceXml = Xml.Replace("</gear>", "<!-- /private/secret --></gear>") },
            "path-in-selection-file" => source with { SourceXml = Xml.Replace("weapons.xml", "/private/weapons.xml") },
            "external-xpath" => source with { SourceXml = Xml.Replace("/chummer/weapons/weapon[type = 'Ranged']", "document('file:///private/secret')") },
            _ => throw new ArgumentOutOfRangeException(nameof(damage))
        };
        Assert.ThrowsExactly<InvalidOperationException>(() => Validate(changed));
    }

    private static CharacterCareerGearPurchaseQuote Quote()
    {
        string settings = "<settings><id>" + Id + "</id></settings>";
        string authority = string.Join('\0', "sr5-career-settings-profile/v1", Id, Digest, Digest, settings);
        return new(Source(), settings, authority, 5020, 1500, 1500, 3520, 6, "", Guid.NewGuid(), Guid.NewGuid(), "<gear />");
    }

    [TestMethod]
    public void Typed_settings_authority_validates_scalars_and_exact_xml()
    {
        Validate(Quote());
        var quote = Quote();
        Assert.ThrowsExactly<InvalidOperationException>(() => Validate(JsonSerializer.SerializeToElement(quote)));
        Assert.ThrowsExactly<InvalidOperationException>(() => Validate(quote with { SettingsXml = "<settings />" }));
        Assert.ThrowsExactly<InvalidOperationException>(() => Validate(quote with { SettingsAuthority = quote.SettingsAuthority.Replace(Digest, "sha256:" + new string('b', 64)) }));
        var unsafeXml = quote.SettingsXml.Replace("</settings>", "<notes>/private/secret</notes></settings>");
        Assert.ThrowsExactly<InvalidOperationException>(() => Validate(quote with
        {
            SettingsXml = unsafeXml,
            SettingsAuthority = quote.SettingsAuthority.Replace(quote.SettingsXml, unsafeXml)
        }));
    }
}
