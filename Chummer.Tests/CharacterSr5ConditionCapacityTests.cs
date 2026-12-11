using System.Xml.Linq;
using Chummer.Application.Characters;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class CharacterSr5ConditionCapacityTests
{
    [TestMethod]
    public void Matching_root_capacity_is_not_damage_and_does_not_change_the_runner()
    {
        var runner = Runner();
        string before = runner.ToString(SaveOptions.DisableFormatting);
        CharacterSr5ConditionCapacity.Validate(runner, body: 3, overflowModifier: 1);
        Assert.AreEqual(before, runner.ToString(SaveOptions.DisableFormatting));
        Assert.AreEqual("2", runner.Element("physicalcmfilled")!.Value);
        Assert.AreEqual("1", runner.Element("stuncmfilled")!.Value);
        Assert.AreEqual(4, CharacterSr5ConditionCapacity.ReadDeclaration(runner));
    }

    [TestMethod]
    public void Native_omission_and_zero_remain_distinct_from_a_capacity_declaration()
    {
        var runner = Runner();
        runner.Element("physicalcmoverflow")!.Remove();
        Assert.AreEqual<int?>(null, CharacterSr5ConditionCapacity.ReadDeclaration(runner));
        CharacterSr5ConditionCapacity.Validate(runner, 3, 1);
        runner.Add(new XElement("physicalcmoverflow", 0));
        Assert.AreEqual<int?>(0, CharacterSr5ConditionCapacity.ReadDeclaration(runner));
        CharacterSr5ConditionCapacity.Validate(runner, 3, 1);
        // No root limit is filled in from a cached Windows display.
        Assert.AreEqual("0", runner.Element("physicalcmoverflow")!.Value);
    }

    [TestMethod]
    public void Nested_Windows_calculated_capacity_is_not_a_root_declaration()
    {
        var runner = Runner();
        runner.Element("physicalcmoverflow")!.Remove();
        runner.Element("calculatedvalues")!.Element("physicalcmoverflow")!.Value = "999";
        CharacterSr5ConditionCapacity.Validate(runner, 3, 1);
        Assert.AreEqual<int?>(null, CharacterSr5ConditionCapacity.ReadDeclaration(runner));
        runner.Add(new XElement("physicalcmoverflow", 5)); // legacy includes death box
        Refused(runner, 3, 1);
        runner.Element("physicalcmoverflow")!.Value = "4";
        CharacterSr5ConditionCapacity.Validate(runner, 3, 1);
    }

    [TestMethod]
    public void Source_changes_and_conflicting_root_limits_are_not_silently_adopted()
    {
        foreach (int value in new[] { 1, 3, 5, 1000000, int.MaxValue })
        {
            var runner = Runner();
            runner.Element("physicalcmoverflow")!.Value = value.ToString();
            Refused(runner, 3, 1);
        }
        Refused(Runner(), 4, 1);
        Refused(Runner(), 3, 2);
        Refused(Runner(), 0, 4);
        Refused(Runner(), 3, -4);
        Refused(Runner(), int.MaxValue, 1);
    }

    [TestMethod]
    public void Missing_unknown_and_malformed_inputs_are_never_inferred()
    {
        foreach (string value in new[] { "", "unknown", "-1", "1.5", "2147483648" })
        {
            var runner = Runner();
            runner.Element("physicalcmoverflow")!.Value = value;
            Refused(runner, 3, 1);
        }
        foreach (string xml in new[]
        {
            "<physicalcmoverflow>4</physicalcmoverflow><physicalcmoverflow>4</physicalcmoverflow>",
            "<physicalcmoverflow source='cached'>4</physicalcmoverflow>",
            "<physicalcmoverflow><value>4</value></physicalcmoverflow>",
            "<physicalcmoverflow xmlns='urn:unknown'>4</physicalcmoverflow>",
            "<physicalcmoverflow>4</physicalcmoverflow><physicalcmoverflow xmlns='urn:unknown'>4</physicalcmoverflow>"
        })
        {
            var runner = Runner();
            runner.Element("physicalcmoverflow")!.ReplaceWith(XElement.Parse("<fields>" + xml + "</fields>").Elements());
            Refused(runner, 3, 1);
        }
        foreach (string field in new[] { "gameedition", "created" })
        {
            var runner = Runner(); runner.Element(field)!.Remove(); Refused(runner, 3, 1);
        }
    }

    [TestMethod]
    public void AI_alternate_tracks_and_other_editions_do_not_get_biological_authority()
    {
        foreach (string flag in new[] { "ai", "depenabled", "physicalcmiscorecm", "stuncmismatrixcm" })
        {
            var runner = Runner(); runner.Add(new XElement(flag, true)); Refused(runner, 3, 1);
            runner.Element(flag)!.Value = "unknown"; Refused(runner, 3, 1);
        }
        foreach (string edition in new[] { "SR4", "SR6", "sr5", "" })
        {
            var runner = Runner(); runner.Element("gameedition")!.Value = edition; Refused(runner, 3, 1);
        }
        var creation = Runner(); creation.Element("created")!.Value = "false"; Refused(creation, 3, 1);
    }

    private static XElement Runner() => XElement.Parse("""
        <character><name>Synthetic overflow capacity regression</name>
        <gameedition>SR5</gameedition><created>true</created>
        <physicalcm>10</physicalcm><physicalcmoverflow>4</physicalcmoverflow>
        <physicalcmfilled>2</physicalcmfilled><stuncm>10</stuncm><stuncmfilled>1</stuncmfilled>
        <calculatedvalues><physicalcm>10</physicalcm><physicalcmoverflow>5</physicalcmoverflow></calculatedvalues>
        </character>
        """);

    private static void Refused(XElement runner, int body, int modifier)
    {
        string before = runner.ToString(SaveOptions.DisableFormatting);
        bool refused = false;
        try { CharacterSr5ConditionCapacity.Validate(runner, body, modifier); }
        catch (Exception ex) when (ex is InvalidDataException or OverflowException) { refused = true; }
        Assert.IsTrue(refused, "Unsupported declaration must remain unavailable.");
        Assert.AreEqual(before, runner.ToString(SaveOptions.DisableFormatting), "Refusal must not repair or reset saved data.");
    }
}
