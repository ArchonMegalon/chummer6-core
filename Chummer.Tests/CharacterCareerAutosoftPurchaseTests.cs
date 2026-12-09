using System.Reflection;
using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class CharacterCareerAutosoftPurchaseTests
{
    // Modeled source unit tests. Actual paid-store acquisition is exercised separately by Journey.
    private const BindingFlags Hidden = BindingFlags.Static | BindingFlags.NonPublic;
    private const string Settings = "<settings><multiplyrestrictedcost>False</multiplyrestrictedcost><multiplyforbiddencost>False</multiplyforbiddencost></settings>";
    private static readonly string Digest = "sha256:" + new string('a',64);
    private static readonly Guid Host = Guid.Parse("75500000-0000-4000-8000-000000000003");
    private static CharacterCareerGearPurchaseSource Source(bool weapon=true, string cost="Rating * 750", int maximum=4)
    {
        Guid id=weapon ? CharacterDroneAutosoftTransaction.TargetingSourceId : Guid.Parse("9d81218f-ee70-4304-9a09-ac865d84b8e0");
        string name=weapon ? "[Weapon] Targeting Autosoft" : "[Model] Maneuvering Autosoft";
        string file=weapon ? "weapons.xml" : "vehicles.xml", xpath=weapon ? "/chummer/weapons/weapon[type = 'Ranged']" : "/chummer/vehicles/vehicle";
        var xml=new XElement("gear",new XElement("id",id),new XElement("name",name),new XElement("category","Autosofts"),
            new XElement("rating",maximum),new XElement("source","SR5"),new XElement("page","270"),new XElement("avail","Rating * 2"),new XElement("cost",cost),
            new XElement("bonus",new XElement("selecttext",new XAttribute("xml",file),new XAttribute("xpath",xpath),new XAttribute("allowedit","True"))));
        return new(id,name,"SR5",xml.ToString(),Digest,Digest,Digest)
        {
            Autosoft=new(weapon ? CharacterCareerGearPurchaseAutosoftKind.Weapon : CharacterCareerGearPurchaseAutosoftKind.Model,
                Digest,Digest,Digest,Digest,[new(Guid.Parse("75500000-0000-4000-8000-000000000009"),weapon?"Ares Alpha":"MCT Fly-Spy","SR5",weapon?"Ranged":"Vehicle",Digest)],
                [new(Host,Guid.NewGuid(),"Vulcan Liegelord",new string('b',64))])
        };
    }
    private static CharacterCareerGearPurchaseCatalogRow Row(CharacterCareerGearPurchaseSource source)
    {
        var binding=new CharacterCareerGearPurchaseBinding("local-single-user",new("typed-autosoft-tests"),1,new string('a',64),new string('a',64),new string('a',64),new string('a',64));
        return (CharacterCareerGearPurchaseCatalogRow)typeof(CharacterCreationLegacySourceProjector).GetMethod("DescribeCareerGearPurchaseSource",Hidden)!.Invoke(null,[source,Settings,binding])!;
    }
    private static CharacterCareerGearPurchaseRequest Request(CharacterCareerGearPurchaseSource source)
        => new(new("typed-autosoft-tests"),Guid.NewGuid(),source.SourceId,3,1,new DateTime(2026,12,6,0,0,0,DateTimeKind.Unspecified),ParentGearId:Host)
            {Autosoft=Row(source).AutosoftChoices!.Single()};
    private static (bool Ok,string Xml,decimal Unit,decimal Total,string Error) Project(CharacterCareerGearPurchaseSource source,CharacterCareerGearPurchaseRequest request)
    {
        object?[] args=[source,request,Settings,Guid.NewGuid(),null,0m,0m,0,"",""];
        bool ok=(bool)typeof(CharacterCreationLegacySourceProjector).GetMethod("TryBuildCareerPurchasedGear",Hidden)!.Invoke(null,args)!;
        return(ok,(string)args[4]!, (decimal)args[5]!, (decimal)args[6]!, (string)args[9]!);
    }
    [TestMethod]
    public void Typed_quote_uses_revised_source_price_rating_choice_and_host()
    {
        foreach(bool weapon in new[]{true,false})
        {
            var source=Source(weapon);var row=Row(source);var request=Request(source);var quote=Project(source,request);
            Assert.IsTrue(row.Supported);Assert.AreEqual(4,row.Ratings!.Maximum);Assert.IsTrue(row.Options.ParentGear.Supported);
            Assert.AreEqual(1m,row.Quantity!.Maximum);Assert.IsTrue(quote.Ok,quote.Error);Assert.AreEqual(2250m,quote.Total);
            Assert.AreEqual("Rating * 750",XElement.Parse(quote.Xml).Element("cost")!.Value);
            Assert.AreEqual(request.Autosoft!.Name,XElement.Parse(quote.Xml).Element("extra")!.Value);
            Assert.AreEqual(Host.ToString("D"),XElement.Parse(quote.Xml).Element("parentid")!.Value);
            Assert.IsFalse(Project(source,request with{Rating=5}).Ok);
        }
    }
    [TestMethod]
    public void Typed_quote_rejects_unsolicited_wrong_type_and_stale_choices_and_zero_cost()
    {
        var source=Source();var request=Request(source);
        foreach(var bad in new[]{request with{Autosoft=null},request with{ParentGearId=null},request with{ParentGearId=Guid.NewGuid()},
            request with{Quantity=2},request with{StackTargetId=Host},request with{Rating=7},
            request with{Autosoft=request.Autosoft! with{Kind=CharacterCareerGearPurchaseAutosoftKind.Model}},
            request with{Autosoft=request.Autosoft! with{Name="other"}},request with{Autosoft=request.Autosoft! with{SourceId=Guid.NewGuid()}},
            request with{Autosoft=request.Autosoft! with{AuthorityDigest=new string('0',64)}},
            request with{Ammunition=new("Assault Rifles",new string('a',64))}})
            Assert.IsFalse(Project(source,bad).Ok);
        var scalar=XElement.Parse(source.SourceXml);scalar.Element("bonus")!.Remove();
        Assert.IsFalse(Project(source with{Autosoft=null,SourceXml=scalar.ToString()},request).Ok,"unsolicited selector");
        var free=Source(cost:"0");Assert.IsFalse(Row(free).Supported,"zero cost cannot grant typed copies");
        var altered=XElement.Parse(source.SourceXml);altered.Element("bonus")!.Add(new XElement("armor",5));
        Assert.IsFalse(Row(source with{SourceXml=altered.ToString()}).Supported,"unconsumed bonus");
        var wrongType=source with{Autosoft=source.Autosoft! with{Choices=[source.Autosoft!.Choices.Single() with{SourceType="Melee"}]}};
        Assert.IsFalse(Row(wrongType).Supported,"wrong source type");
    }
    [TestMethod]
    public void Ordinary_request_and_quote_keep_their_serialized_shape()
    {
        var source=Source();var request=Request(source) with{Autosoft=null,ParentGearId=null};
        source=source with{Autosoft=null};
        var quote=new CharacterCareerGearPurchaseQuote(source,Settings,"policy",1000,100,100,900,0,"",Guid.NewGuid(),Guid.NewGuid(),"<gear/>");
        Assert.IsFalse(JsonSerializer.Serialize(request).Contains("\"Autosoft\""));
        Assert.IsFalse(JsonSerializer.Serialize(source).Contains("\"Autosoft\""));
        Assert.IsFalse(JsonSerializer.Serialize(quote).Contains("\"Host\""));
    }

    [TestMethod]
    public void Missing_autosoft_authority_has_no_selection_and_cannot_quote()
    {
        foreach (bool weapon in new[] { true, false })
        {
            var complete = Source(weapon);
            var missing = complete with { Autosoft = null };
            var row = Row(missing);
            Assert.IsFalse(row.Supported);
            Assert.IsNull(row.Selection);
            CollectionAssert.AreEqual(new[] { "gear_autosoft_choices_unavailable" }, row.Blockers.ToArray());
            Assert.IsFalse(Project(missing, Request(complete)).Ok);
            Assert.IsFalse(Project(missing, Request(complete) with { Autosoft = null, ParentGearId = null }).Ok);
        }
    }
}
