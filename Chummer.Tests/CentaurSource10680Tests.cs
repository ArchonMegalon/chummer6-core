using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Infrastructure.Xml;

// Source-linked regression: the four real stock XML documents are inputs, never
// a Human surrogate or a fabricated enabled Centaur option. This is not native
// finalization/reopen evidence.
#if !CENTAUR10680_SCOPED_SOURCE_CHECK
[Microsoft.VisualStudio.TestTools.UnitTesting.TestClass]
#endif
public sealed class CentaurSource10680Tests
{
#if !CENTAUR10680_SCOPED_SOURCE_CHECK
    [Microsoft.VisualStudio.TestTools.UnitTesting.TestMethod]
    public void Stock_centaur_source_and_owned_kick_fail_closed()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Chummer", "data", "metatypes.xml")))
            directory = directory.Parent;
        if (directory is null) throw new DirectoryNotFoundException("Canonical Chummer/data is required.");
        Run(Path.Combine(directory.FullName, "Chummer", "data"));
    }
#endif
    public static void Run(string data)
    {
        int assertions = 0;
        void Require(bool condition, string message)
        { assertions++; if (!condition) throw new InvalidOperationException(message); }
        var fixture = new Sources(data);
        Require(fixture.TryResolveCentaurSource10680(out var capture), "Stock Centaur must have source-read authority.");
        var metatype = capture!.Metatype;
        Require(metatype.BaseKarma == 60 && metatype.KarmaCost == 60, "Independent stock cost: 60 Karma at multiplier 1.");
        Require(metatype.OptionId == "8768ec05-4fbb-43ae-b3ba-94ba57610069" && metatype.Category == "Metasapient", "Actual biological identity.");
        Require(metatype.Movement.Walk == new CharacterCreationMetatypeMovementRate(1, 1, 0)
            && metatype.Movement.Run == new CharacterCreationMetatypeMovementRate(4, 0, 0)
            && metatype.Movement.Sprint == new CharacterCreationMetatypeMovementRate(4, 1, 0), "Independent ground/swim/fly rates.");
        Require(metatype.Attributes.Single(a => a.AttributeId == "BOD") == new CharacterCreationMetatypeAttributeProjection("BOD", 3, 8, 12)
            && metatype.Attributes.Single(a => a.AttributeId == "MAG") == new CharacterCreationMetatypeAttributeProjection("MAG", 1, 6, 6)
            && metatype.Attributes.Single(a => a.AttributeId == "RES") == new CharacterCreationMetatypeAttributeProjection("RES", 1, 6, 0), "Preserve source attribute ranges, including dormant RES.");
        Require(metatype.GrantedQualities.Count == 4 && metatype.BaseBonuses?.LifestyleCostPercent == 150,
            "Four actual quality declarations and the source lifestyle markup.");
        Require(!metatype.IsEnabled && metatype.Blockers.Count > 0, "This incomplete contribution must not advertise species admission.");

        string seed = CharacterCreationFinalizationDigest.Compute("centaur-source10680");
        Require(CharacterCreationCentaurNaturalWeapon10680.TryBuild(fixture, seed, out var plan), "Stock Kick must materialize from the authoritative source seam.");
        var quality = XElement.Parse(plan!.QualityXml);
        var weapon = XElement.Parse(plan.WeaponXml);
        Require(quality.Element("sourceid")?.Value == "f9cdcb14-7181-4105-b59a-3628663f3be7"
            && quality.Element("qualitysource")?.Value == "Metatype" && quality.Element("bp")?.Value == "0"
            && quality.Element("contributetolimit")?.Value == "False", "Racial origin, identity and free grant are preserved.");
        Require(weapon.Element("sourceid")?.Value == "e4124dde-69f2-4322-884a-620ba7792b82"
            && weapon.Element("damage")?.Value == "({STR}+2)P" && weapon.Element("ap")?.Value == "+1"
            && weapon.Element("reach")?.Value == "1" && weapon.Element("accuracy")?.Value == "Physical"
            && weapon.Element("useskill")?.Value == "Unarmed Combat" && weapon.Element("cost")?.Value == "0"
            && weapon.Element("weapontype")?.Value == "quality",
            "Actual Kick source mechanics survive the native Save projection.");
        Require(plan.ForcedPowerSelection == "Kick: DV ({STR} + 2)P, AP +1, +1 Reach", "Power selecttext cross-references the same Kick.");
        var natural = fixture.Documents["CritterPower"].Root!.Element("powers")!.Elements("power")
            .First(p => p.Element("name")?.Value == "Natural Weapon");
        Require(natural.Element("id")?.Value == "9fc065db-9d63-4e8b-aba9-e19dfba07652"
            && natural.Element("bonus")?.Elements().Single().Name == "selecttext",
            "Stock power is a selection-bearing CritterPower, not another weapon producer.");
        Require(CharacterTraitWeaponOwnership10680.IsBound(quality, [weapon], Guid.Parse(CharacterCreationCentaurNaturalWeapon10680.WeaponId), 0),
            "Canonical trait-owner consumer accepts the produced pair.");
        Require(!CharacterTraitWeaponOwnership10680.IsBound(quality, [weapon, new XElement(weapon)], Guid.Parse(CharacterCreationCentaurNaturalWeapon10680.WeaponId), 0),
            "Canonical owner consumer rejects duplicate Kick.");
        var detached = new XElement(weapon); detached.SetElementValue("parentid", Guid.NewGuid().ToString("D"));
        Require(!CharacterTraitWeaponOwnership10680.IsBound(quality, [detached], Guid.Parse(CharacterCreationCentaurNaturalWeapon10680.WeaponId), 0), "Detached owner refused.");
        var wrongLink = new XElement(quality); wrongLink.SetElementValue("weaponguid", Guid.NewGuid().ToString("D"));
        Require(!CharacterTraitWeaponOwnership10680.IsBound(wrongLink, [weapon], Guid.Parse(CharacterCreationCentaurNaturalWeapon10680.WeaponId), 0), "Forged reverse link refused.");
        Require(CharacterCreationCentaurNaturalWeapon10680.TryBuild(fixture, seed, out var repeated)
            && repeated!.Digest == plan.Digest && repeated.WeaponXml == plan.WeaponXml && repeated.QualityXml == plan.QualityXml, "Repeated observation has stable owner identities and bytes.");

        var saved = XDocument.Parse(new XElement("character", new XElement("qualities", quality), new XElement("weapons", weapon)).ToString());
        Require(CharacterTraitWeaponOwnership10680.IsBound(saved.Root!.Element("qualities")!.Element("quality")!,
            saved.Root.Element("weapons")!.Elements("weapon"), Guid.Parse(CharacterCreationCentaurNaturalWeapon10680.WeaponId), 0),
            "Serialized owner pair reopens through the same canonical ownership predicate.");

        fixture.Context = fixture.Context with { MetatypeKarmaMultiplier = 2 };
        Require(fixture.TryResolveCentaurSource10680(out var doubled) && doubled!.Metatype.KarmaCost == 120, "Current profile multiplier controls the quote.");
        fixture.Context = fixture.Context with { MetatypeKarmaMultiplier = 1, EnabledSourcebooks = ["SR5"] };
        Require(!CharacterCreationCentaurNaturalWeapon10680.TryBuild(fixture, seed, out _), "Disabled RF fails closed.");
        fixture = new Sources(data); fixture.ChangeProfileDuringRead = true;
        Require(!CharacterCreationCentaurNaturalWeapon10680.TryBuild(fixture, seed, out _), "Profile drift during planning fails closed.");
        fixture = new Sources(data); fixture.ChangeWeaponDuringRead = true;
        Require(!CharacterCreationCentaurNaturalWeapon10680.TryBuild(fixture, seed, out _), "Weapon source drift during planning fails closed.");

        foreach (var mutation in new Action<XElement>[] {
            row => row.SetElementValue("resaug", "-1"),
            row => row.SetElementValue("bodaug", "0"),
            row => row.SetElementValue("id", Guid.NewGuid().ToString("D")),
            row => row.SetElementValue("category", "Metahuman"),
            row => row.Element("category")!.SetAttributeValue("condition", "career"),
            row => row.Element("bonus")!.Add(new XElement("unknown", 1)),
            row => row.Element("bonus")!.Element("enableattribute")!.Remove(),
            row => row.Element("resaug")!.SetAttributeValue("condition", "career"),
            row => row.Add(new XElement("resaug", 0)),
            row => row.Add(new XElement("metavariants")),
            row => row.Element("powers")!.Elements("power").Last().SetAttributeValue("select", "Kick: DV 99P, AP +1, +1 Reach") })
        {
            fixture = new Sources(data); mutation(fixture.Row);
            Require(!CharacterCreationCentaurNaturalWeapon10680.TryBuild(fixture, seed, out _), "Malformed/incomplete biological source must fail closed.");
        }
        fixture = new Sources(data);
        fixture.Documents["Weapon"].Root!.Element("weapons")!.Elements("weapon")
            .Single(w => w.Element("id")?.Value == CharacterCreationCentaurNaturalWeapon10680.WeaponId).Add(new XElement("bonus", new XElement("armor", 3)));
        Require(!CharacterCreationCentaurNaturalWeapon10680.TryBuild(fixture, seed, out _), "Unknown weapon effect is refused.");
        Console.WriteLine($"PASS Centaur stock source, grant producer, canonical owner predicate and negative source/profile cases ({assertions} assertions). Native finalization/restart not executed.");
    }

    private sealed class Sources : ICharacterSourceDataContext, ICharacterSheetOwnerSourceContext, ICharacterCreationCentaurSourceContext10680
    {
        internal readonly Dictionary<string, XDocument> Documents;
        internal XElement Row;
        internal CharacterCreationMetatypeSourceContextAuthority Context;
        internal bool ChangeProfileDuringRead, ChangeWeaponDuringRead;
        private int reads, weaponReads;
        public Sources(string data)
        {
            Documents = new[] { ("Metatype", "metatypes.xml"), ("Quality", "qualities.xml"), ("Weapon", "weapons.xml"), ("CritterPower", "critterpowers.xml") }
                .ToDictionary(p => p.Item1, p => XDocument.Load(Path.Combine(data, p.Item2)));
            Row = Documents["Metatype"].Root!.Element("metatypes")!.Elements("metatype").Single(r => r.Element("id")?.Value == CharacterCreationCentaurNaturalWeapon10680.MetatypeId);
            string digest = CharacterCreationFinalizationDigest.Compute("profile10680");
            Context = new(digest, "source-regression", digest, digest, digest, digest, 1, 1, false,
                ["SR5", "RF", "HS", "AET"], ["metatypes.xml"], [], true);
        }
        public bool TryResolveCentaurSource10680(out CharacterCreationCentaurSource10680? source)
        {
            source = null;
            if (!CharacterCreationMetatypeCatalogProjector.TryProjectCentaurSource10680(Row, Context, out var metatype)) return false;
            var receipt = Receipt("Metatype", Row);
            if (ChangeProfileDuringRead && ++reads > 1) receipt = receipt with { ProfileDigest = CharacterCreationFinalizationDigest.Compute("c") };
            var categories = Documents["Weapon"].Root!.Element("categories")!.Elements("category").Where(e => e.Value == "Quality").ToArray();
            var category = categories.Length == 0 ? new XElement("category", "Quality") : categories.Single();
            var categorySource = new CharacterSheetOwnerSource("WeaponCategory", Guid.Empty, "Quality", "",
                category.ToString(SaveOptions.DisableFormatting), CharacterCreationFinalizationDigest.Compute(Documents["Weapon"].ToString(SaveOptions.DisableFormatting)),
                CharacterCreationFinalizationDigest.Compute("d"), CharacterCreationFinalizationDigest.Compute("e"), CharacterCreationFinalizationDigest.Compute("f"));
            var powers = Row.Element("powers")!.Elements("power").Select(declaration =>
            {
                var candidates = Documents["CritterPower"].Root!.Element("powers")!.Elements("power")
                    .Where(p => p.Element("name")?.Value == declaration.Value).ToArray();
                return new CharacterCreationCentaurPowerSource10686(declaration.ToString(SaveOptions.DisableFormatting),
                    Receipt("CritterPower", candidates[0]), candidates.Select(p => Guid.Parse(p.Element("id")!.Value)).ToArray());
            }).ToArray();
            if (powers.Any(p => !Context.EnabledSourcebooks.Contains(p.Source.SourceBook))) return false;
            source = new(metatype, Context, receipt, categorySource) { Powers = powers }; return true;
        }
        private CharacterSheetOwnerSource Receipt(string kind, XElement row) => new(kind, Guid.Parse(row.Element("id")!.Value),
            row.Element("name")!.Value, row.Element("source")!.Value, row.ToString(SaveOptions.DisableFormatting),
            CharacterCreationFinalizationDigest.Compute(Documents[kind].ToString(SaveOptions.DisableFormatting)), CharacterCreationFinalizationDigest.Compute("d"), CharacterCreationFinalizationDigest.Compute("e"), CharacterCreationFinalizationDigest.Compute("f"));
        public bool TryResolveSheetOwnerSource(string kind, Guid id, out CharacterSheetOwnerSource? source) => Resolve(kind, id.ToString("D"), out source);
        public bool TryResolveSheetNamedSource(string kind, string identity, out CharacterSheetOwnerSource? source) => Resolve(kind, identity, out source);
        public bool TryResolveSheetGrantSource(string kind, string identity, out CharacterSheetOwnerSource? source) => Resolve(kind, identity, out source);
        private bool Resolve(string kind, string identity, out CharacterSheetOwnerSource? source)
        {
            source = null;
            if (!Documents.TryGetValue(kind, out var document)) return false;
            var rows = document.Root!.Elements().SelectMany(e => e.Elements()).Where(r => r.Element("id")?.Value == identity || r.Element("name")?.Value == identity).ToArray();
            if (rows is not [var row] || !Context.EnabledSourcebooks.Contains(row.Element("source")!.Value)) return false;
            source = Receipt(kind, row);
            if (kind == "Weapon" && ChangeWeaponDuringRead && ++weaponReads > 1) source = source with { CatalogDigest = CharacterCreationFinalizationDigest.Compute("9") };
            return true;
        }
        public bool TryResolveCyberwareGradeDeviceRating(string grade, string category, out int rating) { rating = 0; return false; }
        public bool TryResolveVehicleModBonuses(string name, string category, out CharacterVehicleModSourceBonuses bonuses) { bonuses = CharacterVehicleModSourceBonuses.Empty; return false; }
        public bool TryResolveSheetWareGrade(string kind, string name, out CharacterSheetOwnerSource? source) { source = null; return false; }
    }
}
