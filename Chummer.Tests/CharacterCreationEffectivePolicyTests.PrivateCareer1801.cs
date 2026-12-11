using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    [DataRow("skillcategorykarmacost", "/character/created")]
    [DataRow("skillcategorykarmacostmultiplier", "/character/created = false")]
    [DataRow("skillcategoryspecializationkarmacostmultiplier", "/character/created = false")]
    public void PrivateCareer1801_saved_College_Education_lifecycle_conditions_are_portable(string effect, string condition)
    {
        // The projector preserves this source bonus in the saved Quality. Its
        // supported XPath-shaped lifecycle literals are not filesystem paths.
        string xml = $"<character><qualities><quality><bonus><{effect}><condition>{condition}</condition></{effect}></bonus></quality></qualities></character>";
        RetainedCharacterRuleSourceInputs.ValidatePortableCharacterDocumentXml(xml);
        // XML-shaped prose cannot grant itself the decoded character's scope.
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            RetainedCharacterRuleSourceInputs.ValidatePortableTransferDocumentText(xml));
    }

    [TestMethod]
    [DataRow("<notes>/character/created</notes>")]
    [DataRow("<qualities><quality><notes>/character/created</notes></quality></qualities>")]
    [DataRow("<qualities><quality><bonus><unknown><condition>/character/created</condition></unknown></bonus></quality></qualities>")]
    [DataRow("<qualities><quality><bonus><skillcategorykarmacost><condition>/private/secret</condition></skillcategorykarmacost></bonus></quality></qualities>")]
    [DataRow("<qualities><quality><bonus><skillcategorykarmacost><condition>/character/created/../../private</condition></skillcategorykarmacost></bonus></quality></qualities>")]
    [DataRow("<qualities><quality><bonus><skillcategorykarmacost><condition>not(/character/created)</condition></skillcategorykarmacost></bonus></quality></qualities>")]
    [DataRow("<qualities><quality><bonus><skillcategorykarmacost><condition xmlns='urn:unknown'>/character/created</condition></skillcategorykarmacost></bonus></quality></qualities>")]
    [DataRow("<qualities><quality><bonus><skillcategorykarmacost><condition><!-- /private/secret -->/character/created</condition></skillcategorykarmacost></bonus></quality></qualities>")]
    public void PrivateCareer1801_saved_quality_scope_keeps_path_and_unknown_expression_denials(string content)
    {
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            RetainedCharacterRuleSourceInputs.ValidatePortableCharacterDocumentXml("<character>" + content + "</character>"));
    }
}
