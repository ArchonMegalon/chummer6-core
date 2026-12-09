using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Xml;

#if !CENTAUR10691_SCOPED_SOURCE_CHECK
[Microsoft.VisualStudio.TestTools.UnitTesting.TestClass]
#endif
public sealed class CentaurBiology10691Tests
{
#if !CENTAUR10691_SCOPED_SOURCE_CHECK
    [Microsoft.VisualStudio.TestTools.UnitTesting.TestMethod]
    public void Actual_centaur_biology_and_saved_owner_closure()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Chummer", "data", "metatypes.xml"))) directory = directory.Parent;
        if (directory is null) throw new DirectoryNotFoundException("Canonical Chummer/data is required.");
        Run(Path.Combine(directory.FullName, "Chummer"));
    }
#endif
    public static void Run(string root)
    {
        int checks = 0;
        void Check(bool value, string message) { checks++; if (!value) throw new InvalidOperationException(message); }
        var character = XElement.Parse("<character><gameedition>SR5</gameedition><settings>e7b7f73d-eb72-50e8-91df-e0b2fa7e6a13</settings><buildmethod>LifeModule</buildmethod><created>False</created><metatype>Human</metatype><metatypeid>a53d885d-a4a4-443d-b6a6-b0a55b0a96c7</metatypeid><metavariant>None</metavariant><metavariantid>00000000-0000-0000-0000-000000000000</metavariantid></character>");
        character.Add(new XElement(CharacterCreationLifestyleMechanicsRules.CapabilityElement, CharacterCreationLifestyleMechanicsRules.Capability),
            new XElement("customdatadirectorynames", new XElement("directoryname", NativeSr5CreationProfiles.PackageDirectory)));
        var resolver = new FileSystemCharacterSourceDataResolver(new FileSystemContentOverlayCatalogService(root, root, null))
            .ForCreationSourceExecution(CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4)!;
        var context = resolver.TryCreateContext(character.ToString()) ?? throw new InvalidOperationException("Actual native profile unavailable.");
        Check(context.TryResolveCreationMetatypeCatalog(out var catalog) && catalog.IsAuthoritative, "Normal current catalog unavailable.");
        var option = catalog.Options.Single(row => row.OptionId == CharacterCreationCentaurNaturalWeapon10680.MetatypeId);
        Check(option.IsEnabled && option.Blockers.Count == 0 && option.BaseKarma == 60 && option.KarmaCost == 60,
            "Normal selected-profile Centaur option must retain its actual cost.");
        Check(context.TryResolveCreationLifeModuleMetatypeSources(new CharacterCreationMetatypeSelectionIdentity(option.OptionId), out var grants)
            && grants.Count == 4 && grants.All(source => CharacterCreationCentaurBiology10691.ValidateQuality(option, source)),
            "Normal racial source lookup must retain all four real grants.");
        string seed = CharacterCreationFinalizationDigest.Compute("actual-centaur-biology10691");
        Check(CharacterCreationCentaurBiology10691.TryBuild(context, seed, out var plan) && plan is not null, "Full biology unavailable.");
        Check(CharacterCreationCentaurBiology10691.TryConsume(context, seed, plan!, out var graph) && graph is not null,
            "Fresh source revalidation rejected its complete contribution.");
        var effects = graph!.Element("improvements")!.Elements().ToArray();
        Check(effects.Count(e => e.Element("improvementttype")?.Value == "AddLimb" && e.Element("improvedname")?.Value == "leg"
            && e.Element("val")?.Value == "2" && e.Element("sourcename")?.Value == option.OptionId) == 1, "Lost source-owned two extra legs.");
        Check(effects.Count(e => e.Element("improvementttype")?.Value == "LifestyleCost" && e.Element("val")?.Value == "150") == 1,
            "Lost or doubled source lifestyle modifier.");
        Check(graph.Element("magenabled")?.Value == "True" && graph.Element("critter")?.Value == "True"
            && effects.Count(e => e.Element("improvementttype")?.Value == "Attribute" && e.Element("improvedname")?.Value == "MAG"
                && e.Element("val")?.Value == "0" && e.Element("unique")?.Value == "enableattribute") == 1,
            "Innate MAG is a source enable, not a fake rating grant.");
        Check(graph.Element("qualities")!.Elements().Count() == 4 && graph.Element("weapons")!.Elements().Count() == 1
            && graph.Element("critterpowers")!.Elements().Count() == 2, "Biology owner closure changed.");
        Check(CharacterCreationCentaurBiology10691.TryBuild(context, seed, out var again)
            && CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(plan, again), "Biology output is nondeterministic.");
        foreach (string type in new[] { "AddLimb", "LifestyleCost", "Attribute" })
        {
            var altered = new XElement(graph);
            altered.Element("improvements")!.Elements().First(e => e.Element("improvementttype")?.Value == type).SetElementValue("val", "999");
            var forged = plan! with { ContributionXml = altered.ToString(SaveOptions.DisableFormatting), Digest = "" };
            forged = forged with { Digest = CharacterCreationFinalizationDigest.Compute(forged) };
            Check(!CharacterCreationCentaurBiology10691.TryConsume(context, seed, forged, out _), "Rehashed biology tampering accepted: " + type);
        }
        var retained = new XElement("character", new XElement("metatype", "Centaur"), new XElement("metatypeid", option.OptionId),
            graph.Elements().Select(e => new XElement(e)));
        Check(CharacterCreationCentaurBiology10691.TryReadCurrent(retained, context, out _), "Saved racial contribution did not reconstruct.");
        var magicRange = option.Attributes.Single(row => row.AttributeId == "MAG");
        var career = new XElement(retained);
        career.Add(new XElement("created", "True"), new XElement("adept", "False"), new XElement("magician", "False"),
            new XElement("resenabled", "False"), new XElement("attributes", new XElement("attribute",
                new XElement("name", "MAG"), new XElement("base", 0), new XElement("karma", 0),
                new XElement("metatypemin", magicRange.Minimum), new XElement("metatypemax", magicRange.Maximum),
                new XElement("metatypeaugmax", magicRange.AugmentedMaximum))));
        Check(context.TryResolveCareerSettingsProfile(out var settingsXml, out var settingsAuthority)
            && settingsAuthority.Length != 0, "Actual Career settings unavailable.");
        var settings = XElement.Parse(settingsXml);
        var magic = CharacterCareerMagicEvaluator.EvaluateCentaurAttribute10691(career, settings, context);
        Check(magic.IsSupported && magic.Magic == 1 && magic.MagicMaximum == 6 && !magic.IsAdept && !magic.IsMagician,
            "Source-owned innate MAG must remain exactly 1/6 without conferring a talent: " + string.Join(",", magic.Blockers));
        Check(CharacterCareerMagicEvaluator.TryGetCentaurAttributeEnable10691(career, settings, context, out var marker)
            && marker?.Parent == career.Element("improvements") && marker.Element("val")?.Value == "0",
            "Legacy editor must receive only the exact authenticated zero-valued marker.");
        Check(!CharacterCareerMagicEvaluator.Evaluate(career, settings, sourceContext: context).IsSupported,
            "Innate MAG must not automatically admit general magical purchases.");
        var forgedCareer = new XElement(career);
        forgedCareer.SetElementValue("metatypeid", "a53d885d-a4a4-443d-b6a6-b0a55b0a96c7");
        Check(!CharacterCareerMagicEvaluator.EvaluateCentaurAttribute10691(forgedCareer, settings, context).IsSupported,
            "Another species must not borrow Centaur innate MAG.");
        Check(!CharacterCareerMagicEvaluator.TryGetCentaurAttributeEnable10691(forgedCareer, settings, context, out _),
            "Legacy editor must reject another species' marker.");
        forgedCareer = new XElement(career);
        forgedCareer.Element("improvements")!.Elements().Single(row => row.Element("improvementttype")?.Value == "Attribute")
            .SetElementValue("val", "1");
        Check(!CharacterCareerMagicEvaluator.EvaluateCentaurAttribute10691(forgedCareer, settings, context).IsSupported,
            "Forged innate rating grant must not receive Career attribute authority.");
        Check(!CharacterCareerMagicEvaluator.TryGetCentaurAttributeEnable10691(forgedCareer, settings, context, out _),
            "Legacy editor must retain its guard for a forged rating effect.");
        forgedCareer = new XElement(career);
        forgedCareer.SetElementValue("resenabled", "True");
        Check(!CharacterCareerMagicEvaluator.EvaluateCentaurAttribute10691(forgedCareer, settings, context).IsSupported,
            "Innate MAG must not admit conflicting RES.");
        retained.Element("critterpowers")!.Elements().First().SetElementValue("grade", "1");
        bool refused;
        try { refused = !CharacterCreationCentaurBiology10691.TryReadCurrent(retained, context, out _); }
        catch (InvalidDataException) { refused = true; }
        Check(refused, "Saved racial power grade tampering accepted.");
        Console.WriteLine($"PASS Centaur10691 actual source biology: {checks} assertions; catalog, ordered grants, innate flags, limbs, lifestyle, owner closure, drift/tamper refusal.");
    }
}
