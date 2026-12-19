using System.Globalization;
using System.Security.Cryptography;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;

namespace Chummer.Infrastructure.Xml;

public sealed partial class FileSystemCharacterCyberwarePurchaseAuthority : ICharacterCreationAugmentationAuthority
{
    public CharacterAugmentationPurchasePreparation PrepareCreationAugmentation(string projectedCreationXml,
        long revision, CharacterAugmentationKind kind, decimal availableNuyen)
    {
        // These are read-only Create projection fields, never a Career lifecycle override.
        // Native ExCon is the active ExCon improvement (Character.cs:43650); absent
        // Essence penalties give the metatype maximum at special acquisition (25055).
        try
        {
            var projected = XElement.Parse(projectedCreationXml);
            if (TryReadBoolean(projected, "created", out bool created) && !created)
            {
                var active = projected.Element("improvements")?.Elements("improvement")
                    .Where(i => ReadOptionalScalar(i, "enabled") is "1" or "True").ToArray() ?? [];
                if (projected.Element("excon") is null)
                    projected.Add(new XElement("excon", active.Any(i => ReadOptionalScalar(i, "improvementttype") == "ExCon") ? "True" : "False"));
                var essence = projected.Element("attributes")?.Elements("attribute")
                    .Where(a => ReadOptionalScalar(a, "name") == "ESS").ToArray() ?? [];
                bool specialEnabled = TryReadBoolean(projected, "magenabled", out bool magic) && magic
                    || TryReadBoolean(projected, "resenabled", out bool resonance) && resonance;
                if (specialEnabled && projected.Element("essenceatspecialstart") is null && essence.Length == 1
                    && TryReadDecimal(essence[0], "metatypemax", out decimal maximum)
                    && !active.Any(i => ReadOptionalScalar(i, "improvementttype").Contains("EssencePenalty", StringComparison.Ordinal)))
                    projected.Add(new XElement("essenceatspecialstart", maximum.ToString(CultureInfo.InvariantCulture)));
                projectedCreationXml = projected.ToString(SaveOptions.DisableFormatting);
            }
        }
        catch (Exception error) when (IsAugmentationDataFailure(error)) { /* Ordinary preparation rejects malformed input. */ }
        var prepared = PrepareAugmentationCore(projectedCreationXml, revision, kind, creation: true);
        var blockers = prepared.Blockers.ToList();
        try
        {
            var root = XElement.Parse(projectedCreationXml);
            var context = _sourceData.TryCreateContext(projectedCreationXml);
            if (root.Name != "character" || !TryReadBoolean(root, "created", out bool created) || created
                || availableNuyen < 0m || context is null
                || !context.TryResolveCareerSettingsProfile(out var profileXml, out var profileAuthority)
                || string.IsNullOrWhiteSpace(profileAuthority))
                throw new InvalidDataException("An exact uncreated runner and settings profile are required.");
            var profile = XElement.Parse(profileXml);
            if (!TryReadAugmentationSettings(profile, out var settings)
                || !TryReadInteger(profile, "availability", out int maximumAvailability) || maximumAvailability < 0
                || !HasSupportedAugmentationDirectories(root, profile, context, prepared.SettingsProfileId))
                throw new InvalidDataException("The exact Create augmentation policy is unavailable.");
            var catalog = _overlays.GetCatalog();
            byte[] bytes = _readAllBytes(Path.Combine(catalog.BaseDataPath, "bioware.xml"));
            if (!FixedEquals(Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), BiowareXmlSha256))
                throw new InvalidDataException("The pinned Bioware source is unavailable.");
            using var stream = new MemoryStream(bytes, writable: false);
            var source = XDocument.Load(stream).Root!;
            string? error = TryCalculateExistingAugmentationEssence(root, settings, source, catalog.BaseDataPath,
                out decimal essence, out decimal maximum, creation: true);
            if (error is not null) blockers.Add(error);
            // Creation uses source base prices; restricted/forbidden Career surcharges do not apply.
            // This is the same lifecycle rule as CharacterCreationLoadoutLegalityPolicy.
            settings = settings with { MultiplyRestrictedCost = false, MultiplyForbiddenCost = false };
            prepared = prepared with
            {
                SettingsXml = profileXml, Settings = settings, AvailableNuyen = availableNuyen,
                CurrentEssence = essence, MaximumEssence = maximum,
                CatalogDigest = AugmentationDigest(new { Schema = "sr5-create-augmentation/v1",
                    prepared.CatalogDigest, profileXml, profileAuthority, maximumAvailability, settings })
            };
            // Refuse uncertain Magic/Resonance consequences before offering purchases.
            var effects = new List<CharacterAugmentationPurchaseEffect>();
            error = ProjectCreationSpecialAttributeLoss(root, profile, maximum, essence, effects);
            if (error is not null) blockers.Add(error);
        }
        catch (Exception error) when (IsAugmentationDataFailure(error))
        { blockers.Add("The exact Create source, Essence or special-attribute context could not be established."); }
        return prepared with { Exact = blockers.Count == 0, Blockers = Normalize(blockers) };
    }

    public CharacterCreationAugmentationMaterialization QuoteCreationAugmentation(
        CharacterAugmentationPurchasePreparation preparation, CharacterAugmentationPurchaseSelection selection,
        Guid instanceId)
    {
        CharacterCreationAugmentationMaterialization Deny(string reason) => new(false, reason, string.Empty,
            new(false, reason, selection, string.Empty, 0, 0, 0, null, null,
                preparation.CurrentEssence, preparation.CurrentEssence, [], string.Empty));
        if (!preparation.Exact) return Deny(preparation.Blockers.FirstOrDefault() ?? "Create authority unavailable.");
        if (selection.Kind != preparation.Kind || selection.Quantity != 1 || selection.FreeCost
            || selection.BlackMarketDiscount || selection.MarkupPercent != 0 || selection.EssenceDiscountPercent != 0)
            return Deny("This Create route supports one standard-price instance per purchase; negotiated prices and Essence discounts require additional authority.");
        try
        {
            var root = XElement.Parse(preparation.CharacterXml);
            if (!TryReadBoolean(root, "created", out bool created) || created || instanceId == Guid.Empty
                || instanceId == selection.SourceId || instanceId == selection.GradeId || ContainsGuid(root, instanceId))
                return Deny("The Create lifecycle or new instance identity changed.");
            var entries = preparation.Entries.Where(e => e.SourceId == selection.SourceId).Take(2).ToArray();
            if (entries.Length != 1) return Deny("The selected source is absent or ambiguous.");
            var entry = entries[0];
            var unit = CharacterCyberwarePurchaseRules.Quote(ToCyberwarePreparation(preparation), ToCyberwareSelection(selection));
            if (!unit.Exact) return Deny(unit.BlockReason);
            var grade = entry.Grades.Single(g => g.Id == selection.GradeId);
            var profile = XElement.Parse(preparation.SettingsXml);
            string availability = entry.AvailabilityExpression.Trim();
            if (!CharacterCyberwarePurchaseRules.TryEvaluateAvailability(availability, selection.Rating, out char suffix))
                return Deny("The selected availability expression is unsupported.");
            if (suffix != '\0') availability = availability[..^1];
            if (!TryReadInteger(profile, "availability", out int maximumAvailability)
                || !CharacterCyberwarePurchaseRules.TryEvaluateSourceExpression(availability, selection.Rating, out decimal value)
                || checked(value + grade.AvailabilityModifier) > maximumAvailability)
                return Deny("This grade and rating exceed the saved Create availability limit.");
            if (preparation.EssenceHoleRating is not null || preparation.EssenceAntiHoleRating is not null)
                return Deny("Essence-hole allocation is not supported in this Create route.");
            decimal? nextEssence = preparation.CurrentEssence - unit.InstalledEssence;
            if (nextEssence is null || nextEssence <= 0 || preparation.MaximumEssence is null)
                return Deny("The purchase would leave non-positive Essence or its Essence cannot be established.");
            var effects = new List<CharacterAugmentationPurchaseEffect>();
            XElement? source = null;
            if (selection.Kind == CharacterAugmentationKind.Bioware)
            {
                source = XElement.Parse(entry.SourceXml);
                string? admission = BiowareCharacterAdmission(source, root, 1);
                if (admission is not null) return Deny(admission);
                if (!TryProjectBiowareEffects(source.Element("bonus"), selection.Rating, out var projected, out var blocker))
                    return Deny(blocker ?? "This Bioware needs unsupported offered inputs.");
                effects.AddRange(projected);
            }
            string? special = ProjectCreationSpecialAttributeLoss(root, profile, preparation.MaximumEssence.Value,
                nextEssence.Value, effects);
            if (special is not null) return Deny(special);
            var quote = new CharacterAugmentationPurchaseQuote(true, null, selection, grade.Name, unit.ChargedCost,
                -unit.ChargedCost, unit.InstalledEssence, null, null, preparation.CurrentEssence, nextEssence,
                effects.ToArray(), string.Empty);
            quote = quote with { QuoteDigest = AugmentationDigest(new { Schema = "sr5-create-augmentation-quote/v1",
                preparation.CharacterDigest, preparation.CatalogDigest, preparation.ContentRevision,
                preparation.AvailableNuyen, instanceId, Quote = quote }) };
            var installation = new XElement("installation");
            installation.Add(new XElement("creationfields", new[] { "excon", "essenceatspecialstart" }
                .Select(name => root.Element(name)).OfType<XElement>().Select(e => new XElement(e))));
            var ware = CreateSavedCyberware(ToCyberwareEntry(entry), grade.Name, ToCyberwareSelection(selection), new(instanceId));
            ware.SetElementValue("improvementsource", selection.Kind.ToString());
            if (source is not null)
            {
                ware.SetElementValue("isgeneware", source.Element("isgeneware") is null ? "False" : "True");
                ware.Element("bonus")!.ReplaceWith(source.Element("bonus") is { } bonus ? new XElement(bonus) : new XElement("bonus"));
                MaterializeBiowareEffects(installation, entry.Name, instanceId,
                    effects.Where(e => e.ImprovementSource == "Bioware"));
            }
            installation.Add(new XElement("cyberwares", ware));
            return new(true, null, installation.ToString(SaveOptions.DisableFormatting), quote);
        }
        catch (Exception error) when (IsAugmentationDataFailure(error))
        { return Deny("The selected Create configuration cannot be quoted exactly."); }
    }

    // Bounded native Character.RefreshEssenceLossImprovements RAW Create branch
    // (Character.cs:46584 onward), including its StandardRound and saved chargen source.
    // Adept PP, attribute modifier stacks and optional maximum-only/shown-value policies
    // require a broader native authority and remain explicitly unavailable here.
    private static string? ProjectCreationSpecialAttributeLoss(XElement root, XElement profile,
        decimal maximumEssence, decimal nextEssence, List<CharacterAugmentationPurchaseEffect> effects)
    {
        if (!TryReadBoolean(root, "magenabled", out bool magic)
            || !TryReadBoolean(root, "resenabled", out bool resonance)
            || !TryReadBoolean(root, "depenabled", out bool depth))
            return "Magic/Resonance enablement is unavailable in this Create projection.";
        if (!magic && !resonance && !depth) return null;
        if (depth || !TryReadBoolean(root, "adept", out bool adept) || adept
            || !TryReadBoolean(profile, "esslossreducesmaximumonly", out bool maximumOnly) || maximumOnly
            || !TryReadBoolean(profile, "specialkarmacostbasedonshownvalue", out bool shown) || shown
            || !TryReadDecimal(root, "essenceatspecialstart", out decimal acquisition) || acquisition != maximumEssence)
            return "This Create special-attribute or adept power-point configuration needs additional Essence-loss authority.";
        var active = root.Element("improvements")?.Elements("improvement")
            .Where(i => ReadOptionalScalar(i, "enabled") is "1" or "True").ToArray() ?? [];
        if (active.Any(i => ReadOptionalScalar(i, "improvementttype") == "Attribute"
                && ReadOptionalScalar(i, "improvedname") is "MAG" or "MAGAdept" or "RES" or "MAGBase" or "RESBase"
                && ReadOptionalScalar(i, "improvementsource") != "EssenceLossChargen"
                && !IsAugmentationAttributeEnableMarker(i)))
            return "An active special-attribute modifier needs Create reconciliation before augmentation purchases.";
        int loss = CharacterCyberwarePurchaseRules.StandardRound(maximumEssence - nextEssence);
        foreach (string name in new[] { magic ? "MAG" : null, resonance ? "RES" : null }.OfType<string>())
        {
            var attributes = root.Element("attributes")?.Elements("attribute")
                .Where(a => ReadOptionalScalar(a, "name") == name).ToArray() ?? [];
            if (attributes.Length != 1 || !TryReadInteger(attributes[0], "base", out int basis)
                || !TryReadInteger(attributes[0], "karma", out int karma)
                || !TryReadInteger(attributes[0], "metatypemin", out int minimum)
                || !TryReadInteger(attributes[0], "metatypemax", out int maximum)
                || basis < 0 || karma < 0 || minimum < 0 || maximum < minimum
                || basis + karma + minimum - loss <= 0 || basis + karma + minimum > maximum)
                return $"The {name} purchase would need special-attribute burn or allocation reconciliation.";
            effects.Add(new("Attribute", name, 0, Minimum: -loss, Maximum: -loss,
                ImprovementSource: "EssenceLossChargen"));
            if (name == "MAG") effects.Add(effects[^1] with { ImprovedName = "MAGAdept" });
        }
        return null;
    }
}
