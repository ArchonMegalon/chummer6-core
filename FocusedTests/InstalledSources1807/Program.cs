using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Reflection;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Xml;

// Real catalog/profile and product resolver/owner traversal. No substituted source
// receipts. This intentionally tests the owner domain, not full character legality.
internal static partial class Program
{
    static string content = "";
    static int passes;
    static readonly XElement Character = XElement.Parse("<character><name>Factory source regression</name><gameedition>SR5</gameedition><metatype>Human</metatype><buildmethod>Priority</buildmethod><created>True</created><settings>223a11ff-80e0-428b-89a9-6ef1c243b8b6</settings><customdatadirectorynames/></character>");
    static readonly Guid Stock = Guid.Parse("f8090e1f-424a-4298-a5d9-f2e6d650ef39");
    static ICharacterSourceDataContext Context(string? directory = null) => new FileSystemCharacterSourceDataResolver(
        new FileSystemContentOverlayCatalogService(directory ?? content, directory ?? content, null)).TryCreateContext(Character.ToString())
        ?? throw new Exception("Real Standard context unavailable");
    static void Check(bool value, string name) { if (!value) throw new Exception("FAIL " + name); Console.WriteLine("PASS " + name); passes++; }
    static CharacterSheetOwnerSource Named(ICharacterSheetOwnerSourceContext source, string kind, string name)
    { Check(source.TryResolveSheetNamedSource(kind, name, out var row) && row is not null, "ordinary parent " + name); return row!; }
    static CharacterSheetOwnerSource Installed(ICharacterSheetOwnerSourceContext source, CharacterSheetOwnerSource[] parents, string kind, string name)
    { Check(source.TryResolveSheetInstalledSource(parents, kind, name, out var row) && row is not null, "installed " + name); return row!; }
    static XElement Saved(string element, XElement row, int rating = 0) => new(element,
        new XElement("guid", Guid.NewGuid()), new XElement("sourceid", row.Element("id")!.Value), new XElement("name", row.Element("name")!.Value),
        new XElement("source", row.Element("source")!.Value), new XElement("category", row.Element("category")?.Value ?? ""),
        new XElement("rating", rating), new XElement("equipped", "True"), new XElement("wirelesson", "False"));
    static XElement Definition(string file, string container, string name) => XDocument.Load(Path.Combine(content,"data",file)).Root!.Element(container)!.Elements().Single(x=>x.Element("name")?.Value==name);
    static XElement Runner(XElement inventory) { var root=new XElement(Character); root.Add(inventory); return root; }
    static XElement Gear(string name, int rating=0)
    {
        var definition=Definition("gear.xml","gears",name); var saved=Saved("gear",definition,rating);
        saved.Add(new XElement("qty",1)); var children=new XElement("children"); saved.Add(children);
        foreach(var instruction in definition.Elements("gears").Elements("usegear"))
        {
            var child=Gear(instruction.Element("name")!.Value,(int?)instruction.Element("rating")??0);
            foreach(string field in new[]{"capacity","maxrating"}) if(instruction.Element(field) is {} value) child.SetElementValue(field,value.Value);
            children.Add(child);
        }
        return saved;
    }
    static XElement Fichetti()
    {
        var weapon = Saved("weapon", Definition("weapons.xml", "weapons", "Fichetti Security 600"));
        weapon.Add(new XElement("accessories", new[]{"Folding Stock","Laser Sight"}.Select(n => Saved("accessory",Definition("weapons.xml","accessories",n)))));
        return Runner(new XElement("weapons",weapon));
    }
    static string? Read(XElement root, string container, string kind, string entry)
    {
        var context = Context();
        var type = typeof(ICharacterSheetOwnerSourceContext).Assembly.GetType("Chummer.Application.Characters.CharacterSheetOwnerGraph",true)!;
        var checks = new List<Func<bool>>();
        var graph = type.GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic).Single().Invoke([root,context,checks,null]);
        try
        {
            type.GetMethod("ReadContainer",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(graph,[root,container,kind,entry,true,container,0]);
            if (!checks.All(c=>c())) return "final-source-recheck";
            return null;
        }
        catch(TargetInvocationException ex) { return ex.InnerException!.Message; }
    }
    static void CatalogFaults()
    {
        string scratch=Path.Combine(Path.GetTempPath(), "factory-catalog-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(scratch,"data"));
        try
        {
            foreach(string path in Directory.EnumerateFiles(Path.Combine(content,"data")))
                File.Copy(path,Path.Combine(scratch,"data",Path.GetFileName(path)));
            string target=Path.Combine(scratch,"data","weapons.xml");
            string original=File.ReadAllText(target);
            foreach(string fault in new[]{"drift","duplicate-id","duplicate-name","missing","duplicate-instruction","disabled-parent"})
            {
                File.WriteAllText(target,original);
                var before=(ICharacterSheetOwnerSourceContext)Context(scratch);
                var parent=Named(before,"Weapon","Fichetti Security 600");
                var xml=XDocument.Parse(original);
                var stock=xml.Root!.Element("accessories")!.Elements().Single(x=>x.Element("id")?.Value==Stock.ToString("D"));
                var weapon=xml.Root!.Element("weapons")!.Elements().Single(x=>x.Element("name")?.Value=="Fichetti Security 600");
                switch(fault)
                {
                    case "drift": stock.Element("rc")!.Value="2"; break;
                    case "duplicate-id": stock.AddAfterSelf(new XElement(stock)); break;
                    case "duplicate-name": var duplicate=new XElement(stock); duplicate.SetElementValue("id",Guid.NewGuid()); stock.AddAfterSelf(duplicate); break;
                    case "missing": stock.Remove(); break;
                    case "duplicate-instruction": weapon.Element("accessories")!.Add(new XElement(weapon.Element("accessories")!.Elements().First())); break;
                    case "disabled-parent": weapon.SetElementValue("source","RG"); break;
                }
                xml.Save(target);
                Check(!before.TryResolveSheetInstalledSource([parent],"WeaponAccessory",Stock.ToString("D"),out _),"live "+fault+" invalidates receipt");
                if(fault is not "drift" and not "disabled-parent")
                {
                    var after=(ICharacterSheetOwnerSourceContext)Context(scratch);
                    if(after.TryResolveSheetNamedSource("Weapon","Fichetti Security 600",out var fresh) && fresh is not null)
                        Check(!after.TryResolveSheetInstalledSource([fresh],"WeaponAccessory",Stock.ToString("D"),out _),"fresh "+fault+" denied");
                    else Check(true,"fresh "+fault+" rejects parent catalog");
                }
                if(fault=="disabled-parent") Check(!((ICharacterSheetOwnerSourceContext)Context(scratch)).TryResolveSheetNamedSource("Weapon","Fichetti Security 600",out _),"fresh disabled parent denied");
                Check(!before.TryResolveSheetOwnerSource("WeaponAccessory",Stock,out _),"failed inventory read does not widen admission "+fault);
            }
        }
        finally { Directory.Delete(scratch,true); }
    }
    static int Main(string[] args)
    {
        content=Path.GetFullPath(args[0]);
        var context=Context(); var sources=(ICharacterSheetOwnerSourceContext)context;
        var parent=Named(sources,"Weapon","Fichetti Security 600");
        Check(parent.SourceBook=="SR5", "parent remains SR5");
        Check(!sources.TryResolveSheetOwnerSource("WeaponAccessory",Stock,out _),"standalone stock denied before installed read");
        var stock=Installed(sources,[parent],"WeaponAccessory","Folding Stock");
        Check(stock.SourceId==Stock && stock.SourceBook=="RG", "installed identity and book retained");
        Check(stock.ProfileDigest==parent.ProfileDigest && stock.PolicyDigest==parent.PolicyDigest,"same profile and policy");
        Check(!sources.TryResolveSheetOwnerSource("WeaponAccessory",Stock,out _) && !sources.TryResolveSheetNamedSource("WeaponAccessory","Folding Stock",out _),"standalone stock still denied after installed read");
        Check(!sources.TryResolveSheetInstalledSource([],"WeaponAccessory","Folding Stock",out _),"missing parent denied");
        Check(!sources.TryResolveSheetInstalledSource([parent with { SourceXml=parent.SourceXml.Replace("Laser Sight","Stock") }],"WeaponAccessory","Folding Stock",out _),"forged parent XML denied");
        Check(!sources.TryResolveSheetInstalledSource([parent with { PolicyDigest=new string('a',64) }],"WeaponAccessory","Folding Stock",out _),"policy downgrade denied");
        Check(!sources.TryResolveSheetInstalledSource([parent],"WeaponAccessory","Stock",out _),"undeclared off-book child denied");
        Check(!sources.TryResolveSheetInstalledSource([parent],"Gear","Universal Connector Cord",out _),"wrong child domain denied");
        Check(!sources.TryResolveSheetInstalledSource([parent],"WeaponAccessory",Guid.NewGuid().ToString(),out _),"forged child ID denied");
        foreach(var pair in new[]{("Beretta 201T","Stock"),("Yamaha Raiden","Electronic Firing"),("Ceska Black Scorpion","Folding Stock"),("Colt Cobra TZ-120","Folding Stock"),("FN P93 Praetor","Stock"),("FN P93 Praetor","Flashlight, Standard"),("HK 227","Folding Stock"),("SCK Model 100","Folding Stock"),("Uzi IV","Folding Stock")})
            Installed(sources,[Named(sources,"Weapon",pair.Item1)],"WeaponAccessory",pair.Item2);
        foreach(var name in new[]{"Erika MCD-1","Microdeck Summit","Microtrónica Azteca 200","Hermes Chariot","Novatech Navigator","Renraku Tsurugi","Sony CIY-720","Shiawase Cyber-5","Fairlight Excalibur"})
            Installed(sources,[Named(sources,"Gear",name)],"Gear","Universal Connector Cord");
        Installed(sources,[Named(sources,"Cyberware","Datajack")],"Gear","Universal Connector Cord");
        Check(!context.TryResolveCareerGearPurchaseSource(Guid.Parse("a2f8d85c-99eb-44ed-b747-ac995f8fec89"),out _),"standalone cord acquisition still denied");
        var alpha=Named(sources,"Weapon","Ares Alpha");
        var smart=Installed(sources,[alpha],"WeaponAccessory","Smartgun System, Internal");
        Installed(sources,[alpha,smart],"Gear","Laser Range Finder");
        Installed(sources,[alpha,smart],"Gear","Camera, Micro");
        Check(!sources.TryResolveSheetInstalledSource([parent,smart],"Gear","Camera, Micro",out _),"forged parent lineage denied");
        var valid=Fichetti();
        string? failure=Read(valid,"weapons","Weapon","weapon");
        Console.WriteLine("FICHETTI_OWNER_RESULT " + (failure??"PASS"));
        // Missing/duplicate/forged mandatory children must fail before any later
        // independent mechanical vocabulary blocker in the owner compiler.
        var missing=Fichetti(); missing.Descendants("accessory").First().Remove();
        Check(Read(missing,"weapons","Weapon","weapon")?.Contains("source-generated-child-missing-or-duplicate")==true,"missing installed child denied");
        var duplicate=Fichetti(); duplicate.Descendants("accessories").Single().Add(new XElement(duplicate.Descendants("accessory").First()));
        Check(Read(duplicate,"weapons","Weapon","weapon")?.Contains("source-generated-child-missing-or-duplicate")==true,"duplicate installed child denied");
        var forged=Fichetti(); forged.Descendants("accessory").First().SetElementValue("sourceid",Guid.NewGuid());
        Check(Read(forged,"weapons","Weapon","weapon")?.Contains("source-generated-child-identity")==true,"forged installed identity denied");
        var extra=Fichetti(); extra.Descendants("accessories").Single().AddFirst(Saved("accessory",Definition("weapons.xml","accessories","Stock")));
        Check(Read(extra,"weapons","Weapon","weapon")?.Contains("owner-source-disabled-missing-or-drifted")==true,"extra off-book child denied");
        var wrongBook=Fichetti(); wrongBook.Descendants("accessory").First().SetElementValue("source","SR5");
        Check(Read(wrongBook,"weapons","Weapon","weapon")?.Contains("owner-source-identity")==true,"forged child book denied");
        var standalone=Runner(new XElement("gears",Saved("gear",Definition("gear.xml","gears","Universal Connector Cord"),1)));
        standalone.Descendants("gear").Single().Add(new XElement("included","True"));
        Check(Read(standalone,"gears","Gear","gear")?.Contains("owner-source-disabled-missing-or-drifted")==true,"saved included flag grants nothing");
        var deck=Runner(new XElement("gears",Gear("Erika MCD-1")));
        string? deckFailure=Read(deck,"gears","Gear","gear"); Console.WriteLine("CYBERDECK_OWNER_RESULT "+(deckFailure??"PASS"));
        Check(deckFailure is null,"cyberdeck complete owner traversal");
        var datajack=Saved("cyberware",Definition("cyberware.xml","cyberwares","Datajack"));
        datajack.Add(new XElement("gears",Gear("Universal Connector Cord",1)));
        string? datajackFailure=Read(Runner(new XElement("cyberwares",datajack)),"cyberwares","Cyberware","cyberware");
        Console.WriteLine("DATAJACK_OWNER_RESULT "+(datajackFailure??"PASS"));
        Check(datajackFailure=="sheet:source-field-unconsumed:cyberwares/0/limit","Datajack admission preserves independent limit guard");
        var inflated=Runner(new XElement("gears",Gear("Erika MCD-1")));
        inflated.Descendants("gear").Single(g=>g.Element("name")?.Value=="Universal Connector Cord").SetElementValue("qty",2);
        Check(Read(inflated,"gears","Gear","gear")?.Contains("installed-gear-quantity")==true,"extra installed quantity denied");
        CatalogFaults();
        Check(failure is null, "Fichetti factory recoil metadata consumed");
        RecoilTests1838();
        if (args is [_, "--rigger-harness", var harness, var fixtures])
        {
            riggerHarness1855 = Path.GetFullPath(harness);
            riggerFixtures1855 = Path.GetFullPath(fixtures);
            UnderbarrelTests1855();
        }
        else Console.WriteLine("SKIP rigger1855: supply --rigger-harness <actual interaction DLL> <fixture directory>");
        Console.WriteLine("RESULT passed="+passes);
        return 0;
    }
}
