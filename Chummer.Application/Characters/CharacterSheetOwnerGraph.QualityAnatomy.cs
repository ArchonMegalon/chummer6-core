using System.Xml;
using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterSheetOwnerGraph
{
    private bool RequiresQualityAnatomy => owners.Any(owner => owner.Kind == "Quality"
        && Text(owner.Source, "limit", "1") == "{arm} - 1");

    // Re-read the exact selected owner on the completed sheet. No digest or
    // cached count from one catalog entry can authorize a different quality.
    internal bool TryReadReconciledQualityAnatomy(CharacterCurrentRuleEnvironmentContext current,
        ICharacterSourceDataContext source, string characterXml, CharacterCareerQualityAnatomySources anatomy,
        Guid sourceId, Guid? ownerId, out int arms, out int copies)
    {
        arms = copies = 0;
        var matches = owners.Where(o => o.Kind == "Quality" && o.SourceId == sourceId
            && Text(o.Source, "limit", "1") == "{arm} - 1").ToArray();
        if (matches.Length == 0 || ownerId.HasValue && matches.Count(o => o.Id == ownerId.Value) != 1)
            return false;
        if (!Current() || characterXml != root.ToString(SaveOptions.DisableFormatting)
            || anatomy.CharacterDigest != CharacterCreationQualitiesRules.ComputeSourceNodeDigest(characterXml)
            || anatomy.Digest != CharacterCareerQualityAnatomySources.ComputeDigest(anatomy)
            || !checks.All(check => check())
            || !TryReadQualityAnatomy(characterXml, sourceId, matches[0].Source.ToString(SaveOptions.DisableFormatting),
                out int resolved, out string digest)
            || anatomy.Digest != digest || matches.Length > resolved - 1 || !Current())
        {
            stockEvaluation?.Invalidate6371();
            return false;
        }
        arms = resolved;
        copies = matches.Length;
        return true;

        bool Current() => stockEvaluation is { } evaluation
            ? ReferenceEquals(current, stockCurrentObservation) && ReferenceEquals(context, source)
                && ReferenceEquals(current.RetainedEvaluation2764, evaluation) && evaluation.Allows(current, source)
            : current.RetainedEvaluation2764 is null && current.IsUnchanged && current.VerifyRetainedArchive();
    }

    private void ValidateQualityAnatomyLimits()
    {
        foreach (var group in owners.Where(owner => owner.Kind == "Quality"
            && Text(owner.Source, "limit", "1") == "{arm} - 1").GroupBy(owner => owner.SourceId))
        {
            var owner = group.First();
            Need(group.Count() <= ReadQualityAnatomyLimit(owner.SourceId, owner.Source, owner.Path),
                "quality-level-outside-source", owner.Path);
        }
    }

    private int ReadQualityAnatomyLimit(Guid sourceId, XElement source, string path)
    {
        // Called only after every owner and every saved improvement is reconciled.
        // Both proofs consume the actual document, including all inventory.
        string characterXml = root.ToString(SaveOptions.DisableFormatting);
        string sourceXml = source.ToString(SaveOptions.DisableFormatting);
        Need(TryReadQualityAnatomy(characterXml, sourceId, sourceXml, out int arms, out string digest),
            "quality-anatomy-unavailable", path);
        sourceEvidence.Add(digest);
        checks.Add(() => TryReadQualityAnatomy(characterXml, sourceId, sourceXml,
            out int freshArms, out string freshDigest) && freshArms == arms && freshDigest == digest);
        return arms - 1;
    }

    private bool TryReadQualityAnatomy(string characterXml, Guid sourceId, string sourceXml,
        out int arms, out string digest)
    {
        arms = 0;
        digest = string.Empty;
        try
        {
            if (!context.TryResolveCareerQualityMetatype(out var metatype, out var metatypeAuthority)
                || !context.TryResolveCareerSettingsProfile(out var settings, out var settingsAuthority)
                || !context.TryResolveCareerQualityAnatomySources(out var anatomy) || anatomy is null
                || anatomy.Schema != CharacterCareerQualityAnatomySources.Sr5CareerV1
                || anatomy.MetatypeXml != metatype || anatomy.MetatypeAuthority != metatypeAuthority
                || string.IsNullOrWhiteSpace(metatypeAuthority)
                || anatomy.SettingsXml != settings || anatomy.SettingsAuthority != settingsAuthority
                || string.IsNullOrWhiteSpace(settings) || string.IsNullOrWhiteSpace(settingsAuthority)
                || string.IsNullOrWhiteSpace(anatomy.QualityInputsAuthority)
                || anatomy.Qualities is null
                || !anatomy.Qualities.All(typed => typed is not null
                    && Guid.TryParseExact(typed.SourceId, "D", out var id)
                    && context.TryResolveCareerQualitySource(id, out var raw) && raw is not null
                    && raw.SourceId == id
                    && Parse(raw.RawSourceXml).ToString(SaveOptions.DisableFormatting) == typed.CanonicalSourceXml)
                // Sheet and anatomy resolvers must describe the same quality source.
                || !anatomy.Qualities.Any(typed => typed.SourceId == sourceId.ToString("D")
                    && typed.CanonicalSourceXml == sourceXml)) return false;
            bool equipped = owners.Any(owner => owner.Kind is "Weapon" or "Gear" or "Armor" or "Lifestyle" or "Vehicle");
            int resolved;
            if (equipped ? !TryResolveEquippedQualityArmCount(characterXml, anatomy, out resolved)
                : !CharacterCreationLegacySourceProjector.TryResolveCareerArmCount(characterXml, anatomy, out resolved)) return false;
            if (resolved is not (>= 2 and <= 101)) return false;
            arms = resolved;
            digest = anatomy.Digest;
            return true;
        }
        catch (Exception error) when (error is XmlException or InvalidDataException or InvalidOperationException
            or ArgumentException or FormatException or OverflowException) { return false; }
    }

    private bool TryResolveEquippedQualityArmCount(string characterXml,
        CharacterCareerQualityAnatomySources anatomy, out int arms)
    {
        arms = 0;
        // This is a sheet proof over the already compiled graph, not an extension
        // of Career purchase/Creation authority. No inventory or effects are removed.
        if (sources is null || anatomy.Digest != CharacterCareerQualityAnatomySources.ComputeDigest(anatomy)
            || anatomy.CharacterDigest != CharacterCreationQualitiesRules.ComputeSourceNodeDigest(characterXml)
            || characterXml != root.ToString(SaveOptions.DisableFormatting)
            || root.Name != "character" || root.HasAttributes
            || !bool.TryParse(Scalar(root, "created"), out bool created) || !created
            || Scalar(root, "gameedition") != "SR5"
            || Scalar(root, "buildmethod") != anatomy.BuildMethod || Scalar(root, "settings") != anatomy.SettingsProfileId
            || Scalar(root, "metatypeguid") != anatomy.MetatypeId
            || Scalar(root, "metavariantguid", "") != anatomy.MetavariantId
            || Scalar(root, "metavariant", "") != anatomy.MetavariantName
            || anatomy.MetavariantName is not ("" or "None")
            || anatomy.MetavariantId.Length != 0 && (!Guid.TryParseExact(anatomy.MetavariantId, "D", out var variant)
                || variant != Guid.Empty)
            || anatomy.Qualities.Any(source => !CharacterCreationTalentQualitySourceRules.IsValidSource(source)
                || source.ForcedSelection.Length != 0 || source.GrantedGearSources is not { Count: 0 })
            || anatomy.Qualities.Select(source => source.SourceId).Distinct(StringComparer.Ordinal).Count() != anatomy.Qualities.Count
            || owners.Any(owner => owner.Kind is not ("Quality" or "Metatype" or "Weapon" or "Gear" or "Armor"
                or "Lifestyle" or "LifestyleQuality" or "Vehicle"))
            || owners.Select(owner => owner.Id).Distinct().Count() != owners.Count
            || Node(root, "gear")?.HasElements == true && Node(root, "gears")?.HasElements == true
            || qualityGrantParents.Count != 0 || suppressedOwners.Count != 0
            || Effects.Length > CharacterCareerReputationProjector.MaximumRowsPerContainer
            || Effects.Any(effect => Text(effect, "improvementttype") == "AddLimb")
            || owners.Concat(stockDroneOwners11124.Values).Any(owner => owner.Kind != "Metatype" && owner.Source.Descendants()
                .Any(node => node.Name.LocalName is "addlimb" or "limbslot" or "limbslotcount")))
            return false;

        var metatypes = owners.Where(owner => owner.Kind == "Metatype").ToArray();
        if (metatypes.Length != 1) return false;
        var metatype = Parse(anatomy.MetatypeXml);
        if (!XNode.DeepEquals(Parse(metatypes[0].Source.ToString(SaveOptions.DisableFormatting)), metatype)
            || metatype.Name != "metatype" || metatype.HasAttributes
            || Scalar(metatype, "id") != anatomy.MetatypeId
            || Scalar(metatype, "name") != Scalar(root, "metatype")) return false;
        foreach (string field in new[] { "bonus", "qualities", "powers" })
            if (!EmptyQualityAnatomy(metatype, field)) return false;
        foreach (string field in new[] { "cyberwares", "biowares", "powers", "spells", "complexforms",
            "critterpowers", "martialarts", "programs", "aiprograms", "initiationgrades", "metamagics", "arts",
            "enhancements", "drugs", "lifemodules", "sustainedspells", "stackedfoci", "mentors", "mentorspirits" })
            if (!EmptyQualityAnatomy(root, field)) return false;

        // Personal purchases remain flat. The only additional ordinary gear is
        // the exact factory gear of a separately authenticated stock drone.
        foreach (var owner in owners.Where(owner => owner.Kind is "Weapon" or "Gear" or "Armor"))
        {
            string container = owner.Saved.Parent?.Name.LocalName ?? "";
            bool factoryGear = IsQualityAnatomyStockFactoryGear(owner);
            if (!factoryGear && (!ReferenceEquals(owner.Saved.Parent?.Parent, root)
                || !(owner.Kind switch { "Weapon" => container == "weapons", "Armor" => container == "armors",
                    _ => container is "gear" or "gears" })
                || Scalar(owner.Saved, "parentid", "").Length != 0 || owner.Rating != 0)
                || Flag(owner.Saved, "cyberware", false) || Flag(owner.Saved, "includedinparent", false)) return false;
            foreach (string field in new[] { "bonus", "wirelessbonus", "firstlevelbonus", "pairbonus", "wirelesspairbonus",
                "children", "gear", "gears", "accessories", "underbarrel", "underbarrels", "mods", "armormods",
                "weapons", "cyberwares", "biowares", "addweapon", "addvehicle", "weaponbonus", "flechetteweaponbonus", "ammobonus" })
                if (!EmptyQualityAnatomy(owner.Source, field) || !EmptyQualityAnatomy(owner.Saved, field)) return false;
            if (owner.Kind == "Weapon" && (Scalar(owner.Source, "type") != "Ranged"
                || Scalar(owner.Saved, "type") != "Ranged"
                || Scalar(owner.Saved, "category") != Scalar(owner.Source, "category"))) return false;
            if (owner.Kind == "Gear" && !factoryGear && (Scalar(owner.Source, "category") != "Ammunition"
                || Scalar(owner.Saved, "category") != "Ammunition"
                || Scalar(owner.Source, "ammoforweapontype") != "gun" || Dec(owner.Saved, "qty") < 0)) return false;
        }
        if (!HasQualityAnatomyNativeInventory()) return false;

        // Key compares the fields of each saved row. Check the surrounding XML
        // separately so equivalent field serialization cannot hide extra content.
        if (Node(root, "improvements") is { } improvements
            && (!ElementContent(improvements) || !improvements.Elements().All(ElementContent))) return false;

        // The source compiler above has proved the complete graph contains no limb
        // contributor (including disabled/wireless sources). Apply the same native
        // Character.LimbCount("arm") identity as the shared Career proof.
        int candidate = 1 + (int)Math.Round(0m, MidpointRounding.AwayFromZero) + 1;
        var qualities = owners.Where(owner => owner.Kind == "Quality").ToArray();
        if (qualities.Length > CharacterCareerReputationProjector.MaximumRowsPerContainer
            || qualities.Select(owner => owner.SourceId.ToString("D")).Distinct(StringComparer.Ordinal).Count() != anatomy.Qualities.Count)
            return false;
        var first = new HashSet<Guid>();
        var effects = new List<XElement>();
        foreach (var owner in qualities)
        {
            var source = anatomy.Qualities.SingleOrDefault(item => item.SourceId == owner.SourceId.ToString("D"));
            string origin = Scalar(owner.Saved, "qualitysource");
            if (source is null || source.CanonicalSourceXml != owner.Source.ToString(SaveOptions.DisableFormatting)
                || !ReferenceEquals(owner.Saved.Parent, Node(root, "qualities"))
                || !Enum.TryParse<CharacterCareerQualityOrigin>(origin, out var parsedOrigin)
                || !Enum.IsDefined(parsedOrigin) || parsedOrigin.ToString() != origin
                || !CharacterCreationLegacySourceProjector.TryBuildCareerQualityInstance(source.CanonicalSourceXml,
                    owner.SourceId, owner.Id, candidate, first.Add(owner.SourceId), out _, out var saved, out var compiled))
                return false;
            // Preserve the shared proof's complete saved-quality comparison and its
            // cosmetic allowances; unknown or duplicated rule fields remain invalid.
            if (owner.Saved.HasAttributes || owner.Saved.Elements().Any(node => node.Name.Namespace != XNamespace.None)
                || owner.Saved.Elements().GroupBy(node => node.Name).Any(group => group.Count() != 1)
                || owner.Saved.Elements().Any(node => saved.Element(node.Name) is null)) return false;
            foreach (var node in saved.Elements().Where(node => node.Name.LocalName is not
                ("notes" or "notesColor" or "print" or "qualitysource" or "contributetolimit")))
                if (Node(owner.Saved, node.Name.LocalName) is not { } actual
                    || !XNode.DeepEquals(NormalizeQualityAnatomy(actual), NormalizeQualityAnatomy(node))) return false;
            effects.AddRange(compiled);
        }
        // Ordinary equipment has no character bonus. Compare the entire graph, not
        // a filtered subset of rows claiming to belong to the selected quality.
        if (!effects.Select(Key).Order(StringComparer.Ordinal).SequenceEqual(Effects.Select(Key).Order(StringComparer.Ordinal)))
            return false;
        foreach (string flag in new[] { "magenabled", "resenabled", "depenabled", "adept", "magician", "technomancer", "ai" })
        {
            string value = Scalar(root, flag, "");
            if (value.Length != 0 && (!bool.TryParse(value, out bool enabled) || enabled)) return false;
        }
        arms = candidate;
        return true;

        static bool ElementContent(XElement node) => !node.HasAttributes
            && node.Nodes().All(child => child is XElement || child is XText text && string.IsNullOrWhiteSpace(text.Value));

        static string Scalar(XElement node, string field, string? fallback = null)
        {
            string value = Text(node, field, fallback);
            if (value != value.Trim()) throw new InvalidDataException();
            return value;
        }
    }

    private static bool EmptyQualityAnatomy(XElement parent, string field)
        => Node(parent, field) is not { } node
            || !node.HasAttributes && !node.HasElements && string.IsNullOrWhiteSpace(node.Value);

    private static XElement NormalizeQualityAnatomy(XElement node)
    {
        var copy = new XElement(node);
        foreach (var container in copy.DescendantsAndSelf().Where(item => item.HasElements))
            container.Nodes().OfType<XText>().Where(text => string.IsNullOrWhiteSpace(text.Value)).Remove();
        return copy;
    }
}
