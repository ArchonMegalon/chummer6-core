using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Xml;

internal static partial class Program
{
    static string riggerHarness1855 = "", riggerFixtures1855 = "";
    static XElement Rigger1855(string name = "mounted")
    {
        var fixture = Path.Combine(riggerFixtures1855, name + ".chum5");
        var assembly = Assembly.LoadFrom(riggerHarness1855);
        var method = assembly.GetType("AfterRunAuthorityHarness", true)!.GetMethod("RiggerReadRunner10819", BindingFlags.NonPublic | BindingFlags.Static)!;
        var resolver = new FileSystemCharacterSourceDataResolver(new FileSystemContentOverlayCatalogService(content, content, null));
        return XElement.Parse((string)method.Invoke(null, new object[] { resolver, content, File.ReadAllText(fixture) })!);
    }
    static XElement Launcher1855(XElement root) => root.Descendants("weapon").Single(w => w.Element("name")?.Value == "Ares Alpha Grenade Launcher");
    static void UnderbarrelTests1855()
    {
        var root = Rigger1855();
        var read = RecoilRead1838(root);
        Check(read.Error is null, "real normal rigger weapon owners: " + read.Error);
        string id = Launcher1855(root).Element("guid")!.Value;
        Check(read.Values.Any(v => v.Entity == id && v.Metric == CharacterRuleEffectMetric.Selected), "factory launcher visited as its own source owner");
        Check(RecoilRead1838(XElement.Parse(root.ToString())).Error is null, "real factory launcher save/reopen");
        var unequipped = new XElement(root); Launcher1855(unequipped).Parent!.Parent!.SetElementValue("equipped", "False");
        var disabled = RecoilRead1838(unequipped);
        Check(disabled.Error is null && disabled.Values.Any(v => v.Entity == id && v.Metric == CharacterRuleEffectMetric.Enabled && v.Flag == false),
            "owned factory launcher inherits unequipped parent without losing identity");
        foreach (var (field, value) in new[] { ("parentid", Guid.NewGuid().ToString()), ("included", "False"), ("cost", "1"),
            ("qty", "2"), ("sourceid", Guid.NewGuid().ToString()), ("source", "RG"), ("equipped", "maybe"),
            ("accuracy", "99"), ("damage", "20P"), ("ap", "-99"), ("useskill", "Pistols"), ("ammo", "99(c)"), ("ammobonus", "12") })
        {
            var bad = new XElement(root); Launcher1855(bad).SetElementValue(field, value);
            Check(RecoilRead1838(bad).Error is not null, "factory launcher rejects " + field);
        }
        var missing = new XElement(root); Launcher1855(missing).Remove();
        Check(RecoilRead1838(missing).Error?.Contains("underbarrel-child-missing-or-duplicate") == true, "missing factory launcher rejected");
        var duplicate = new XElement(root); Launcher1855(duplicate).AddAfterSelf(new XElement(Launcher1855(duplicate)));
        Check(RecoilRead1838(duplicate).Error?.Contains("underbarrel-child-missing-or-duplicate") == true, "duplicate factory launcher rejected");
        var extra = new XElement(root); var addition = new XElement(Launcher1855(extra));
        addition.SetElementValue("guid", Guid.NewGuid()); addition.SetElementValue("included", "False");
        Launcher1855(extra).AddAfterSelf(addition);
        Check(RecoilRead1838(extra).Error?.Contains("underbarrel-addition-unconsumed") == true, "separate addition cannot borrow factory authority");
        FactoryDrone1855(root);
        AutosoftInventory1855();
        UnderbarrelSources1855(root);
    }

    static void FactoryDrone1855(XElement root)
    {
        var drone = root.Element("vehicles")!.Element("vehicle")!;
        Check(CharacterStockDroneFactory1855.TryRead(drone, Context(), out var mods) && mods.Length == 1,
            "real factory Rigger Interface reconciles through stock writer");
        Check(CharacterStockDroneFactory1855.TryRead(XElement.Parse(drone.ToString()), Context(), out _), "factory drone save/reopen");
        var imported = new XElement(drone); imported.Element("mods")!.Element("mod")!.SetElementValue("guid", Guid.NewGuid());
        Check(CharacterStockDroneFactory1855.TryRead(imported, Context(), out _), "native factory instance retains its own saved GUID");
        foreach (var (field, value) in new[] { ("sourceid", Guid.NewGuid().ToString()), ("included", "False"), ("cost", "999"),
            ("slots", "1"), ("rating", "2"), ("equipped", "False"), ("wirelesson", "True"), ("ammobonus", "4") })
        {
            var bad = new XElement(drone); bad.Element("mods")!.Element("mod")!.SetElementValue(field, value);
            Check(!CharacterStockDroneFactory1855.TryRead(bad, Context(), out _), "factory drone rejects " + field);
        }
        var missing = new XElement(drone); missing.Element("mods")!.RemoveNodes();
        Check(!CharacterStockDroneFactory1855.TryRead(missing, Context(), out _), "missing factory Rigger Interface rejected");
        var duplicate = new XElement(drone); duplicate.Element("mods")!.Add(new XElement(duplicate.Element("mods")!.Element("mod")!));
        Check(!CharacterStockDroneFactory1855.TryRead(duplicate, Context(), out _), "extra factory Rigger Interface rejected");
    }

    static string? Derived1855(XElement root, string? directory = null)
    {
        var resolver = new FileSystemCharacterSourceDataResolver(new FileSystemContentOverlayCatalogService(directory ?? content, directory ?? content, null));
        return CharacterSheetDerivedQuery.Parse(root.ToString(SaveOptions.DisableFormatting), resolver).UnavailableReason;
    }

    static void AutosoftInventory1855()
    {
        var root = Rigger1855("autosoft");
        Check(Derived1855(root) is null, "normal autosoft full sheet with independent owned copy");
        Check(Derived1855(XElement.Parse(root.ToString())) is null, "normal autosoft save/reopen full sheet");
        foreach (var (field, value) in new[] { ("qty", "2"), ("rating", "7"), ("extra", "Unknown Drone"),
            ("parentid", Guid.NewGuid().ToString()), ("included", "True"), ("active", "True") })
        {
            var bad = new XElement(root); bad.Element("gears")!.Element("gear")!.SetElementValue(field, value);
            Check(Derived1855(bad) is not null, "independent autosoft rejects " + field);
        }
        var inactive = new XElement(root); inactive.Element("gears")!.Element("gear")!.SetElementValue("equipped", "False");
        Check(Derived1855(inactive) is null, "owned unequipped program does not become an active character effect");
        var native = new XElement(root);
        var gear = native.Element("gears")!.Element("gear")!;
        var graph = typeof(ICharacterSheetOwnerSourceContext).Assembly.GetType("Chummer.Application.Characters.CharacterSheetOwnerGraph", true)!;
        var writer = graph.GetMethods(BindingFlags.NonPublic | BindingFlags.Static).Single(m => m.Name == "Improvement" && m.GetParameters()[0].ParameterType == typeof(string));
        native.Element("improvements")!.Add((XElement)writer.Invoke(null,
            new object[] { "Gear", gear.Element("guid")!.Value, true, "Text", gear.Element("extra")!.Value,
                0m, 0m, 0m, 0m, 0m, false, "", 1, "", "" })!);
        Check(Derived1855(native) is null, "existing exact native Text improvement remains supported");
        var forged = new XElement(root);
        forged.Element("improvements")!.Add(new XElement("improvement",
            new XElement("sourcename", forged.Element("gears")!.Element("gear")!.Element("guid")!.Value),
            new XElement("improvementsource", "Gear"), new XElement("improvementttype", "Text"), new XElement("improvedname", "forged")));
        Check(Derived1855(forged) is not null, "independent autosoft cannot hide linked character effects");
    }

    static void UnderbarrelSources1855(XElement root)
    {
        string scratch = Path.Combine(Path.GetTempPath(), "rigger-source-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(scratch, "data"));
        try
        {
            foreach (string file in Directory.EnumerateFiles(Path.Combine(content, "data")))
                File.Copy(file, Path.Combine(scratch, "data", Path.GetFileName(file)));
            string path = Path.Combine(scratch, "data", "weapons.xml"), original = File.ReadAllText(path);
            var xml = XDocument.Parse(original);
            var launcher = xml.Descendants("weapon").Single(w => w.Element("name")?.Value == "Ares Alpha Grenade Launcher");
            launcher.SetElementValue("ammo", "8(c)"); xml.Save(path);
            Check(RecoilRead1838(root, scratch).Error is not null, "changed current launcher capacity rejects stale saved configuration");
            var current = new XElement(root); Launcher1855(current).SetElementValue("ammo", "8(c)");
            Check(RecoilRead1838(current, scratch).Error is null, "launcher consumes current source capacity through stock magazine routine");
            launcher.SetElementValue("source", "RG"); xml.Save(path);
            Check(RecoilRead1838(current, scratch).Error is not null, "disabled launcher source rejected");
            File.WriteAllText(path, original);
            xml = XDocument.Parse(original);
            var alpha = xml.Descendants("weapon").Single(w => w.Element("name")?.Value == "Ares Alpha");
            alpha.Element("underbarrels")!.Add(new XElement(alpha.Element("underbarrels")!.Element("underbarrel")!)); xml.Save(path);
            Check(RecoilRead1838(root, scratch).Error is not null, "duplicate factory declaration rejected");
        }
        finally { Directory.Delete(scratch, true); }
    }
}
