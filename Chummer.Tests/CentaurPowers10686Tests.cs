using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Xml;

#if !CENTAUR10680_SCOPED_SOURCE_CHECK
[Microsoft.VisualStudio.TestTools.UnitTesting.TestClass]
#endif
public sealed class CentaurPowers10686Tests
{
    private const string Natural = "9fc065db-9d63-4e8b-aba9-e19dfba07652";
    private const string Search = "4f694634-7c91-4534-a9ff-7f8ae3002a1e";
    private static readonly Guid Parent = Guid.Parse("b7d12d26-665c-4d2c-88c6-2de8f25ff2e5");
    private static readonly string Seed = CharacterCreationFinalizationDigest.Compute("centaur-powers10686");

#if !CENTAUR10680_SCOPED_SOURCE_CHECK
    [Microsoft.VisualStudio.TestTools.UnitTesting.TestMethod]
    public void Actual_native_profile_centaur_powers_and_source_mutations()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Chummer", "data", "metatypes.xml"))) directory = directory.Parent;
        if (directory is null) throw new DirectoryNotFoundException("Canonical Chummer/data is required.");
        Run(Path.Combine(directory.FullName, "Chummer"));
    }
#endif

    public static void Run(string sourceRoot)
    {
        int assertions = 0;
        void Require(bool pass, string message)
        { assertions++; if (!pass) throw new InvalidOperationException(message); Console.WriteLine("PASS " + message); }
        bool Build(ICharacterSourceDataContext? context, out CharacterCreationCentaurNaturalWeaponPlan10680? plan)
        { plan = null; return context is not null && CharacterCreationCentaurNaturalWeapon10680.TryBuild(context, Seed, out plan); }
        bool Consume(ICharacterSourceDataContext context, CharacterCreationCentaurNaturalWeaponPlan10680 plan)
            => CharacterCreationCentaurNaturalWeapon10680.TryConsume10686(context, Seed, plan, Parent, out _);
        var original = Context(sourceRoot, false)!;
        Require(Build(original, out var plan), "Actual profile produces both powers and the existing Kick pair");
        Require(!((ICharacterSheetOwnerSourceContext)original).TryResolveSheetGrantSource("CritterPower", "Natural Weapon", out _),
            "Generic colliding-name lookup remains refused; no global relaxation");
        Require(plan!.Centaur.Powers.Select(p => p.Source.SourceId.ToString("D")).SequenceEqual(new[] { Search, Natural }),
            "Actual source order selects SR5 Search and mundane Natural Weapon IDs");
        Require(CharacterCreationCentaurNaturalWeapon10680.TryConsume10686(original, Seed, plan, Parent, out var contribution),
            "Current source-compiled owner graph consumes both racial powers");
        var powers = contribution!.Element("critterpowers")!.Elements("critterpower").ToArray();
        Require(powers.Length == 2 && contribution.Element("weapons")!.Elements().Count() == 1
            && powers.Select(p => p.Element("guid")!.Value).Distinct().Count() == 2
            && powers.All(p => p.Element("rating")!.Value == "0" && p.Element("counttowardslimit")!.Value == "False")
            && powers[0].Element("extra")!.Value == "" && powers[1].Element("extra")!.Value == plan.ForcedPowerSelection,
            "Two distinct free racial power owners retain the forced selection and only one weapon");
        var markers = contribution.Element("improvements")!.Elements().Where(e => e.Element("improvementttype")?.Value == "CritterPower").ToArray();
        Require(markers.Length == 2 && markers.All(e => e.Element("improvementsource")?.Value == "Metatype")
            && markers.Select(e => e.Element("improvedname")!.Value).Order().SequenceEqual(powers.Select(p => p.Element("guid")!.Value).Order()),
            "Both canonical Metatype improvement markers point to their owned powers");
        Require(!plan.Centaur.Metatype.IsEnabled, "Partial Centaur contribution does not globally enable the species");

        foreach (string field in new[] { "sourceid", "extra", "rating", "counttowardslimit" })
        {
            var changed = XElement.Parse(plan.PowerXml[1]);
            changed.SetElementValue(field, field == "sourceid" ? Search : field == "extra" ? "Forged Kick" : field == "rating" ? "1" : "True");
            var forged = plan with { PowerXml = new[] { plan.PowerXml[0], changed.ToString(SaveOptions.DisableFormatting) }, Digest = "" };
            forged = forged with { Digest = CharacterCreationFinalizationDigest.Compute(forged) };
            Require(!Consume(original, forged), "Recomputed digest cannot admit tampered power " + field);
        }
        Require(!Consume(original, plan with { PowerXml = [plan.PowerXml[0], plan.PowerXml[1], plan.PowerXml[1]] }), "Duplicate owned power is refused");
        Require(!Consume(original, plan with { WeaponXml = plan.WeaponXml + plan.WeaponXml }), "Duplicate weapon is refused");
        var sourceTamper = plan.Centaur.Powers.ToArray();
        sourceTamper[1] = sourceTamper[1] with { OrderedCandidateIds = sourceTamper[1].OrderedCandidateIds.Reverse().ToArray() };
        Require(!Consume(original, plan with { Centaur = plan.Centaur with { Powers = sourceTamper } }), "Forged source precedence receipt is refused");
        Require(!CharacterCreationCentaurNaturalWeapon10680.TryConsume10686(original, Seed, plan, Guid.Parse(powers[0].Element("guid")!.Value), out _),
            "A power owner cannot also be its metatype parent");

        using (var fixture = new Fixture(sourceRoot))
        {
            fixture.Books("HS");
            Require(Build(fixture.Context(), out var changed) && changed!.Centaur.Powers[1].Source.SourceId.ToString("D") == Natural
                && changed.Digest != plan.Digest, "Changed enabled books retain the first eligible source with a new receipt");
            Require(!Consume(fixture.Context()!, plan), "Old profile receipt cannot authorize a changed profile");
        }
        using (var fixture = new Fixture(sourceRoot))
        {
            fixture.Books("SR5");
            Require(!Build(fixture.Context(), out _), "Disabled first source cannot fall through to the enabled HS Natural Weapon");
        }
        using (var fixture = new Fixture(sourceRoot))
        {
            var first = fixture.Row(Natural); first.SetElementValue("source", "HT");
            fixture.Custom("override_first_book_critterpowers.xml", first); fixture.Books("HT");
            var context = fixture.Context();
            Require(context is ICharacterSheetOwnerSourceContext sources
                && sources.TryResolveSheetOwnerSource("CritterPower", Guid.Parse("edd8b53d-ada6-4106-b8ef-111b5cb1fb40"), out _)
                && !Build(context, out _), "Enabled later power is independently resolvable but cannot replace the disabled first power");
        }
        using (var fixture = new Fixture(sourceRoot))
        {
            var natural = fixture.Row(Natural); natural.SetElementValue("page", "777");
            var search = fixture.Row(Search); search.SetElementValue("page", "778");
            fixture.Custom("override_powers_critterpowers.xml", natural, search);
            Require(Build(fixture.Context(), out var changed) && XElement.Parse(changed!.PowerXml[0]).Element("page")!.Value == "778"
                && XElement.Parse(changed.PowerXml[1]).Element("page")!.Value == "777" && Consume(fixture.Context()!, changed),
                "Selected ID overrides preserve order, source receipts and native saved power fields");
        }
        using (var fixture = new Fixture(sourceRoot))
        {
            fixture.Custom("amend_remove_critterpowers.xml", new XElement("power", new XAttribute("amendoperation", "remove"), new XElement("id", Natural)));
            Require(Build(fixture.Context(), out var changed) && changed!.Centaur.Powers[1].Source.SourceId.ToString("D") == "edd8b53d-ada6-4106-b8ef-111b5cb1fb40"
                && Consume(fixture.Context()!, changed), "Explicit removal advances document order to the source-backed HS power");
            fixture.Books("HS");
            Require(!Build(fixture.Context(), out _), "Removed SR5 plus disabled surviving HS power is refused");
        }
        using (var fixture = new Fixture(sourceRoot))
        {
            var appended = fixture.Row(Search); appended.SetElementValue("id", "00000001-0000-4000-8000-000000000001");
            fixture.Custom("custom_appended_critterpowers.xml", appended);
            Require(Build(fixture.Context(), out var changed) && changed!.Centaur.Powers[0].Source.SourceId.ToString("D") == Search
                && changed.Centaur.Powers[0].OrderedCandidateIds.Last().ToString("D") == "00000001-0000-4000-8000-000000000001",
                "Custom append follows document order even when its GUID sorts before stock");
        }
        using (var fixture = new Fixture(sourceRoot))
        {
            fixture.Custom("amend_ambiguous_critterpowers.xml", new XElement("power", new XAttribute("amendoperation", "remove"), new XElement("name", "Natural Weapon")));
            Require(!Build(fixture.Context(), out _), "Ambiguous name-only removal refuses the contribution");
        }
        using (var fixture = new Fixture(sourceRoot))
        {
            var appended = fixture.Row(Search); appended.SetElementValue("id", "00000001-0000-4000-8000-000000000001");
            fixture.Custom("custom_duplicate_critterpowers.xml", appended, new XElement(appended));
            Require(!Build(fixture.Context(), out _), "Duplicate new IDs in one custom fragment cannot be silently deduplicated");
        }
        using (var fixture = new Fixture(sourceRoot))
        {
            fixture.EditPowers(doc => doc.Root!.Element("powers")!.Add(fixture.Row(Natural)));
            Require(!Build(fixture.Context(), out _), "Duplicate catalog source ID is refused");
        }
        using (var fixture = new Fixture(sourceRoot))
        {
            fixture.EditPowers(doc => doc.Root!.Element("powers")!.Elements("power").Single(p => p.Element("id")!.Value == Natural)
                .Element("bonus")!.Add(new XElement("armor", 99)));
            Require(!Build(fixture.Context(), out _), "Unconsumed power mechanics refuse production");
        }
        using (var fixture = new Fixture(sourceRoot))
        {
            var context = fixture.Context()!;
            Require(Build(context, out var before), "Source drift case starts from an admitted contribution");
            fixture.EditPowers(doc => doc.Root!.Element("powers")!.Elements("power").Single(p => p.Element("id")!.Value == Natural).SetElementValue("page", "779"));
            Require(!Consume(context, before!), "Source mutation invalidates an already captured context");
            Require(!Consume(fixture.Context()!, before!), "Fresh context also refuses the stale source receipt");
        }
        Console.WriteLine($"PASS actual-profile Centaur powers, ordered overrides/removals, enablement, ambiguity, drift and tampering ({assertions} assertions).");
    }

    private static ICharacterSourceDataContext? Context(string root, bool extra)
    {
        var character = XElement.Parse("<character><gameedition>SR5</gameedition><settings>e7b7f73d-eb72-50e8-91df-e0b2fa7e6a13</settings><buildmethod>LifeModule</buildmethod><created>False</created><metatype>Human</metatype><metatypeid>a53d885d-a4a4-443d-b6a6-b0a55b0a96c7</metatypeid><metavariant>None</metavariant><metavariantid>00000000-0000-0000-0000-000000000000</metavariantid></character>");
        character.Add(new XElement(CharacterCreationLifestyleMechanicsRules.CapabilityElement, CharacterCreationLifestyleMechanicsRules.Capability));
        character.Add(new XElement("customdatadirectorynames", new XElement("directoryname", NativeSr5CreationProfiles.PackageDirectory),
            extra ? new XElement("directoryname", Fixture.Package) : null));
        return new FileSystemCharacterSourceDataResolver(new FileSystemContentOverlayCatalogService(root, root, null))
            .ForCreationSourceExecution(CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4)!.TryCreateContext(character.ToString(SaveOptions.DisableFormatting));
    }

    private sealed class Fixture : IDisposable
    {
        internal const string Package = "Centaur powers source check 10686";
        private readonly string root = Path.Combine(Path.GetTempPath(), "centaur10686-" + Guid.NewGuid().ToString("N"));
        private bool extra;
        public Fixture(string original)
        {
            Directory.CreateDirectory(Path.Combine(root, "data"));
            foreach (var file in Directory.GetFiles(Path.Combine(original, "data"))) File.Copy(file, Path.Combine(root, "data", Path.GetFileName(file)));
            var destination = Path.Combine(root, "customdata", NativeSr5CreationProfiles.PackageDirectory); Directory.CreateDirectory(destination);
            foreach (var file in Directory.GetFiles(Path.Combine(original, "customdata", NativeSr5CreationProfiles.PackageDirectory))) File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
        }
        public ICharacterSourceDataContext? Context() => CentaurPowers10686Tests.Context(root, extra);
        private string Powers => Path.Combine(root, "data", "critterpowers.xml");
        public XElement Row(string id) => new(XDocument.Load(Powers).Root!.Element("powers")!.Elements("power").Single(p => p.Element("id")!.Value == id));
        public void EditPowers(Action<XDocument> edit) { var doc = XDocument.Load(Powers); edit(doc); doc.Save(Powers); }
        private void Profile(Action<XElement> edit)
        {
            var path = Path.Combine(root, "data", NativeSr5CreationProfiles.SettingsFile); var doc = XDocument.Load(path);
            edit(doc.Descendants("setting").Single(p => p.Element("id")?.Value == NativeSr5CreationProfiles.LifeModules)); doc.Save(path);
        }
        public void Books(string remove) => Profile(profile => profile.Element("books")!.Elements("book").Where(b => b.Value == remove).Remove());
        public void Custom(string file, params XElement[] rows)
        {
            if (!extra)
            {
                Directory.CreateDirectory(Path.Combine(root, "customdata", Package));
                File.WriteAllText(Path.Combine(root, "customdata", Package, "manifest.xml"), "<manifest><guid>76e4ed54-b002-4ae6-964e-72fdb2254a63</guid><version>1.0</version></manifest>");
                Profile(profile => profile.Element("customdatadirectorynames")!.Add(new XElement("customdatadirectoryname",
                    new XElement("directoryname", "76e4ed54-b002-4ae6-964e-72fdb2254a63>1.0"), new XElement("enabled", "True"), new XElement("order", 1))));
                extra = true;
            }
            new XDocument(new XElement("chummer", new XElement("powers", rows))).Save(Path.Combine(root, "customdata", Package, file));
        }
        public void Dispose() => Directory.Delete(root, recursive: true);
    }
}
