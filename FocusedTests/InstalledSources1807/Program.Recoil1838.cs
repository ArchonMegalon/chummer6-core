using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;

internal static partial class Program
{
    static (string? Error, CharacterRuleEffectValue[] Values) RecoilRead1838(XElement root, string? directory = null)
    {
        var type = typeof(ICharacterSheetOwnerSourceContext).Assembly.GetType("Chummer.Application.Characters.CharacterSheetOwnerGraph", true)!;
        var checks = new List<Func<bool>>();
        var graph = type.GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single()
            .Invoke([root, Context(directory), checks, null]);
        try
        {
            type.GetMethod("ReadContainer", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(graph, [root, "weapons", "Weapon", "weapon", true, "weapons", 0]);
            var values = (IReadOnlyList<CharacterRuleEffectValue>)type.GetMethod("RuleEffectOwners2912", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(graph, null)!;
            return (checks.All(c => c()) ? null : "source-recheck", values.ToArray());
        }
        catch (TargetInvocationException ex) { return (ex.InnerException!.Message, []); }
    }

    static XElement Stock1838(XElement root) => root.Descendants("accessory").Single(a => a.Element("name")?.Value == "Folding Stock");
    static void RecoilValues1838(XElement root, int normal, int deployed, string label, string? directory = null)
    {
        var result = RecoilRead1838(root, directory);
        Check(result.Error is null, label + " admitted: " + result.Error);
        var values = result.Values.Where(v => v.Metric == CharacterRuleEffectMetric.Modifier
            && v.Qualifier.StartsWith("accessory-recoil-compensation-", StringComparison.Ordinal)).ToArray();
        Check(values.Length == 2 && values.Single(v => v.Qualifier.EndsWith("without-deployables", StringComparison.Ordinal)).Number == normal
            && values.Single(v => v.Qualifier.EndsWith("with-deployables", StringComparison.Ordinal)).Number == deployed,
            label + " exact alternative recoil subtotals");
    }

    static void RecoilTests1838()
    {
        RecoilValues1838(Fichetti(), 0, 1, "frozen Fichetti absent legacy copies");
        var noSelectionCopy = Fichetti();
        Stock1838(noSelectionCopy).Element("equipped")!.Remove();
        noSelectionCopy.Element("weapons")!.Element("weapon")!.Element("equipped")!.Remove();
        RecoilValues1838(noSelectionCopy, 0, 1, "native default equipped selection");
        var saved = Fichetti();
        var stock = Stock1838(saved);
        stock.SetElementValue("rc", "1"); stock.SetElementValue("rcgroup", "2"); stock.SetElementValue("rcdeployable", "True");
        RecoilValues1838(saved, 0, 1, "native saved source copies");
        stock.SetElementValue("equipped", "False");
        RecoilValues1838(saved, 0, 0, "unequipped accessory");
        stock.SetElementValue("equipped", "True");
        saved.Element("weapons")!.Element("weapon")!.SetElementValue("equipped", "False");
        RecoilValues1838(saved, 0, 0, "unequipped parent");
        saved.Element("weapons")!.Element("weapon")!.SetElementValue("equipped", "True");
        RecoilValues1838(XElement.Parse(saved.ToString()), 0, 1, "saved reopen");
        foreach (var (field, value, error) in new[] {
            ("rc", "99", "saved-source-mismatch"), ("rcgroup", "1", "saved-source-mismatch"),
            ("rcdeployable", "False", "saved-source-mismatch"), ("rcdeployable", "maybe", "invalid-boolean"),
            ("rc", "Rating", "value-unconsumed"), ("rcgroup", "-1", "value-unconsumed"),
            ("equipped", "maybe", "invalid-boolean"), ("deployed", "True", "modifier-unconsumed"),
            ("usedeployable", "True", "modifier-unconsumed"), ("recoil", "4", "modifier-unconsumed"),
            ("rcbonus", "4", "modifier-unconsumed") })
        {
            var bad = new XElement(saved); Stock1838(bad).SetElementValue(field, value);
            Check(RecoilRead1838(bad).Error?.Contains(error, StringComparison.Ordinal) == true, "saved " + field + "=" + value + " refused");
            Stock1838(bad).SetElementValue("equipped", "False");
            if (field != "equipped") Check(RecoilRead1838(bad).Error?.Contains(error, StringComparison.Ordinal) == true, "unequipped forged " + field + " refused");
        }
        var duplicate = Fichetti(); Stock1838(duplicate).Add(new XElement("rcdeployable", "True"), new XElement("rcdeployable", "True"));
        Check(RecoilRead1838(duplicate).Error?.Contains("duplicate-or-namespaced-field") == true, "duplicate saved deployable refused");
        var nested = Fichetti(); Stock1838(nested).Add(new XElement("rcdeployable", new XElement("value", "True")));
        Check(RecoilRead1838(nested).Error?.Contains("non-scalar-field") == true, "nested saved deployable refused");
        RecoilCatalogVariants1838();
    }

    static void RecoilCatalogVariants1838()
    {
        string scratch = Path.Combine(Path.GetTempPath(), "recoil-catalog-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(scratch, "data"));
        try
        {
            foreach (string input in Directory.EnumerateFiles(Path.Combine(content, "data")))
                File.Copy(input, Path.Combine(scratch, "data", Path.GetFileName(input)));
            string path = Path.Combine(scratch, "data", "weapons.xml"), original = File.ReadAllText(path);
            foreach (string? flag in new string?[] { null, "False", "false", "0", "True", "true", "1" })
            {
                var xml = XDocument.Parse(original);
                var source = xml.Root!.Element("accessories")!.Elements().Single(a => a.Element("id")?.Value == Stock.ToString("D"));
                source.Element("rcdeployable")!.Remove();
                if (flag is not null) source.Add(new XElement("rcdeployable", flag));
                xml.Save(path);
                int normal = flag is "True" or "true" or "1" ? 0 : 1;
                var runner = Fichetti();
                RecoilValues1838(runner, normal, 1, "catalog boolean " + (flag ?? "absent"), scratch);
                Stock1838(runner).SetElementValue("rcdeployable", normal == 0 ? "True" : "False");
                RecoilValues1838(runner, normal, 1, "saved boolean reconciliation " + (flag ?? "absent"), scratch);
            }
            foreach (string fault in new[] { "empty", "unknown", "attribute", "nested", "duplicate", "rc-expression", "group-expression", "unknown-modifier" })
            {
                var xml = XDocument.Parse(original);
                var source = xml.Root!.Element("accessories")!.Elements().Single(a => a.Element("id")?.Value == Stock.ToString("D"));
                var flag = source.Element("rcdeployable")!;
                switch (fault)
                {
                    case "empty": flag.Value = ""; break;
                    case "unknown": flag.Value = "sometimes"; break;
                    case "attribute": flag.SetAttributeValue("enabled", "True"); break;
                    case "nested": flag.ReplaceNodes(new XElement("value", "True")); break;
                    case "duplicate": source.Add(new XElement(flag)); break;
                    case "rc-expression": source.SetElementValue("rc", "Rating+1"); break;
                    case "group-expression": source.SetElementValue("rcgroup", "unknown"); break;
                    case "unknown-modifier": source.Add(new XElement("rcbonus", "5")); break;
                }
                xml.Save(path);
                Check(RecoilRead1838(Fichetti(), scratch).Error is not null, "malformed source " + fault + " refused");
            }
            File.WriteAllText(path, original);
            var weapon = Saved("weapon", Definition("weapons.xml", "weapons", "AK-97"));
            weapon.Add(new XElement("accessories", new[] { "Bipod", "Gyro Mount", "Shock Pad", "Tripod", "Gas-Vent 2 System" }
                .Select(name => Saved("accessory", Definition("weapons.xml", "accessories", name)))));
            var grouped = Runner(new XElement("weapons", weapon));
            // Restricted: fixed group 1 max(2,6) + ungrouped 2 = 8;
            // deployable groups 1 and 2 = 6+1. Both alternatives count once.
            RecoilValues1838(grouped, 8, 15, "restricted catalog groups", scratch);
            string settingsPath = Path.Combine(scratch, "data", "settings.xml");
            var settings = XDocument.Load(settingsPath);
            foreach (var flag in settings.Descendants("restrictrecoil")) flag.Value = "False";
            settings.Save(settingsPath);
            RecoilValues1838(grouped, 10, 17, "unrestricted catalog groups", scratch);
            foreach (var flag in settings.Descendants("restrictrecoil")) flag.Value = "unknown";
            settings.Save(settingsPath);
            Check(RecoilRead1838(grouped, scratch).Error is not null, "unknown recoil-group setting refused");
        }
        finally { Directory.Delete(scratch, true); }
    }
}
