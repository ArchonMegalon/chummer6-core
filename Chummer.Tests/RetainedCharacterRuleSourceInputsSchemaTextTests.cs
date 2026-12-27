using System.Text;
using System.Xml;
using Chummer.Application.Content;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class RetainedCharacterRuleSourceInputsSchemaTextTests
{
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void Portable_import_preserves_scalar_fragments_and_exact_bytes(bool fragmented, bool utf16)
    {
        string focus = fragmented
            ? "<![CDATA[]]>not(<![CDATA[/spell/]]><!--ordinary comment-->alchemical)<![CDATA[]]>"
            : "not(/spell/alchemical)";
        string phase = fragmented ? "/character/<![CDATA[created]]> = false" : "/character/created = false";
        string ammo = fragmented ? "10(c)<![CDATA[/]]>20(c)" : "10(c)/20(c)";
        string character = "<character><name>Zoë 東京</name><gears><gear><bonus><spellcategory><condition>"
            + focus + "</condition></spellcategory></bonus></gear></gears>"
            + "<qualities><quality><bonus><skillcategorykarmacost><condition>" + phase
            + "</condition></skillcategorykarmacost></bonus></quality></qualities></character>";
        // Empty and successive scalars must reset both the text and its classifier.
        string source = "<chummer><gears><gear><bonus><specificskill><condition>" + focus
            + "</condition><condition></condition><condition /><condition>" + phase
            + "</condition></specificskill></bonus></gear></gears><weapons><weapon><ammo>" + ammo
            + "</ammo><ammo></ammo><ammo>5(c)</ammo></weapon></weapons></chummer>";
        byte[] sourceBytes = utf16
            ? [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(source)]
            : Encoding.UTF8.GetBytes(source);
        var original = Inputs(sourceBytes, character).ToPortable();
        byte[] archive = original.Export();
        string digest = RetainedCharacterRuleSourceInputs.Digest(archive);

        var restored = RetainedCharacterRuleSourceInputs.Import(archive, digest);

        Assert.IsTrue(restored.IsPortable);
        Assert.AreEqual(character, restored.CharacterXml);
        CollectionAssert.AreEqual(sourceBytes,
            restored.ReadAllBytes(Path.Combine(restored.Catalog.BaseDataPath, "source.xml")));
        CollectionAssert.AreEqual(archive, restored.Export());
        Assert.AreEqual(digest, RetainedCharacterRuleSourceInputs.Digest(restored.Export()));
    }

    [TestMethod]
    [DataRow("<child />")]
    [DataRow("<![CDATA[]]><child />")]
    [DataRow("not(/spell/alchemical)<child />")]
    [DataRow("not(/spell/alchemical)<![CDATA[ | /private/value]]>")]
    [DataRow("/character/created = 'C:<![CDATA[\\Users\\private]]>'")]
    [DataRow("/character/created = '&amp;#4<![CDATA[7;private/value]]>'")]
    [DataRow("<!-- /private/value -->not(/spell/alchemical)")]
    [DataRow("<?note /private/value?>not(/spell/alchemical)")]
    public void Portable_source_rejects_nested_nodes_and_paths_across_fragments(string value)
    {
        var inputs = Inputs(Encoding.UTF8.GetBytes(RuleCondition(value)));
        Assert.ThrowsExactly<InvalidOperationException>(() => inputs.ToPortable());
    }

    [TestMethod]
    [DataRow("<condition xmlns='urn:unknown'>not(/spell/alchemical)</condition>")]
    [DataRow("<condition note='/private/value'>not(/spell/alchemical)</condition>")]
    [DataRow("<condition>not(<![CDATA[/spell/alchemical)]]></condition><notes>/private/value</notes>")]
    [DataRow("<condition>not(<![CDATA[/spell/alchemical)]]></condition><condition>/private/value</condition>")]
    public void Scalar_scope_and_sibling_rejection_remain_strict(string fields)
    {
        string xml = "<chummer><gears><gear><bonus><specificskill>" + fields
            + "</specificskill></bonus></gear></gears></chummer>";
        Assert.ThrowsExactly<InvalidOperationException>(() => ValidateSource(xml));
    }

    [TestMethod]
    [DataRow("10(c)<![CDATA[/private/value]]>")]
    [DataRow("<![CDATA[]]><child />")]
    public void Ammunition_scalar_keeps_path_and_nested_element_rejection(string value)
        => Assert.ThrowsExactly<InvalidOperationException>(() => ValidateSource(
            "<chummer><weapons><weapon><ammo>" + value + "</ammo></weapon></weapons></chummer>"));

    [TestMethod]
    [DataRow("gears/gear/bonus/spellcategory", "not(<![CDATA[/spell/alchemical)]]> | /private/value")]
    [DataRow("qualities/quality/bonus/skillcategorykarmacost", "/character/<![CDATA[created]]>/../../private")]
    [DataRow("improvements/improvement", "<![CDATA[]]><child />")]
    public void Saved_character_scalar_keeps_its_narrow_classifier(string ancestry, string value)
    {
        string[] elements = ancestry.Split('/');
        string xml = "<character>" + string.Concat(elements.Select(name => "<" + name + ">"))
            + "<condition>" + value + "</condition>"
            + string.Concat(elements.Reverse().Select(name => "</" + name + ">")) + "</character>";
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            RetainedCharacterRuleSourceInputs.ValidatePortableCharacterDocumentXml(xml));
    }

    [TestMethod]
    public void Fragmented_expression_keeps_length_and_nesting_limits()
    {
        string[] values =
        [
            "/character/<![CDATA[" + new string('a', 4096) + "]]>",
            new string('(', 33) + "<![CDATA[/character/created]]>" + new string(')', 33)
        ];
        foreach (string value in values)
            Assert.ThrowsExactly<InvalidOperationException>(() => ValidateSource(RuleCondition(value)));
    }

    [TestMethod]
    public void Import_rechecks_changed_bytes_and_rejects_a_newly_digest_bound_private_path()
    {
        var inputs = Inputs(Encoding.UTF8.GetBytes(RuleCondition("not(/spell/alchemical)"))).ToPortable();
        byte[] original = inputs.Export();
        string digest = RetainedCharacterRuleSourceInputs.Digest(original);
        _ = RetainedCharacterRuleSourceInputs.Import(original, digest);
        byte[] changed = original.ToArray();
        byte[] marker = Encoding.UTF8.GetBytes("not(/spell/alchemical)");
        int offset = changed.AsSpan().IndexOf(marker);
        Assert.IsTrue(offset >= 0);
        Encoding.UTF8.GetBytes("not(/local/alchemical)").AsSpan().CopyTo(changed.AsSpan(offset, marker.Length));

        Assert.ThrowsExactly<InvalidOperationException>(() => RetainedCharacterRuleSourceInputs.Import(changed, digest));
        Assert.ThrowsExactly<InvalidOperationException>(() => RetainedCharacterRuleSourceInputs.Import(
            changed, RetainedCharacterRuleSourceInputs.Digest(changed)));
        CollectionAssert.AreEqual(original, RetainedCharacterRuleSourceInputs.Import(original, digest).Export());
    }

    [TestMethod]
    public void Single_value_schema_scalars_do_not_allocate_an_extra_full_text_copy()
    {
        // Compare equal-sized scalar values through the same reader and privacy
        // entry point. Numeric text needs no expression scratch buffer. The plain
        // narrative path already retains one reader value without copying it.
        string value = new('1', 32 * 1024);
        string conditions = string.Concat(Enumerable.Repeat("<condition>" + value + "</condition>", 32));
        string narratives = string.Concat(Enumerable.Repeat("<narrative>" + value + "</narrative>", 32));
        string schema = "<chummer><gears><gear><bonus><specificskill>" + conditions
            + "</specificskill></bonus></gear></gears></chummer>";
        string plain = "<chummer><gears><gear><bonus><specificskill>" + narratives
            + "</specificskill></bonus></gear></gears></chummer>";
        ValidateSource(plain);
        ValidateSource(schema);

        long plainBytes = AllocatedByValidation(plain);
        long schemaBytes = AllocatedByValidation(schema);

        // The old builder plus ToString copies add over 4 MiB for these values.
        // Allow ample reader/classification overhead, but no full scalar copy.
        Assert.IsTrue(schemaBytes < plainBytes + 512 * 1024L,
            $"Schema validation allocated {schemaBytes} bytes; plain validation allocated {plainBytes} bytes.");
    }

    private static long AllocatedByValidation(string xml)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        ValidateSource(xml);
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    private static void ValidateSource(string xml)
    {
        using var text = new StringReader(xml);
        using var reader = XmlReader.Create(text, RetainedCharacterRuleSourceInputs.XmlSettings());
        RetainedCharacterRuleSourceInputs.ValidatePortableRuleSourceXml(reader);
    }

    private static string RuleCondition(string value)
        => "<chummer><gears><gear><bonus><specificskill><condition>" + value
            + "</condition></specificskill></bonus></gear></gears></chummer>";

    private static RetainedCharacterRuleSourceInputs Inputs(byte[] source, string character = "<character />")
    {
        // Synthetic paths only: all test inputs stay in memory.
        string root = Path.Combine(Path.GetTempPath(), "chummer-schema-scalar-tests");
        string data = Path.Combine(root, "data");
        string path = Path.Combine(data, "source.xml");
        return new(new ContentOverlayCatalog(data, Path.Combine(root, "lang"), []), character, "policy", "profile", [],
            new Dictionary<string, byte[]> { [path] = source }, new Dictionary<string, bool> { [path] = true }, []);
    }
}
