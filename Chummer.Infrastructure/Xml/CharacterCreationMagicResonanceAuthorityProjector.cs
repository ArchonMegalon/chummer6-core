using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Infrastructure.Xml;

internal sealed record CharacterCreationMagicResonanceProjectionContext(
    string SettingsProfileId,
    CharacterCreationPrerequisiteAuthority PrerequisiteAuthority,
    string PrioritiesInputsDigest,
    string MetatypesInputsDigest,
    string TraditionsInputsDigest,
    string StreamsInputsDigest,
    string PowersInputsDigest,
    string SpellsInputsDigest,
    string ComplexFormsInputsDigest,
    string QualitiesInputsDigest,
    string GearInputsDigest,
    string CustomDataInputsDigest,
    IReadOnlyList<string> EnabledSourcebooks,
    IReadOnlyList<string> SourceAnchorIds,
    IReadOnlyList<string> Blockers)
{
    public CharacterCreationMysticAdeptPowerPointPolicy? MysticAdeptPowerPointPolicy { get; init; }
    public Func<string, string?>? ResolveAdeptSkillSource { get; init; }
    public bool PrePurchaseInputs { get; init; }
}

/// <summary>
/// Strict projection of the source catalogs used by the SR5 Standard Priority
/// Magic/Resonance step. A row with semantics not explicitly understood remains
/// visible but disabled; the projector never infers hidden bonus/prerequisite logic.
/// </summary>
internal static class CharacterCreationMagicResonanceAuthorityProjector
{
    public static CharacterCreationMagicResonanceAuthority Project(
        IReadOnlyList<XElement> metatypes,
        IReadOnlyList<XElement> traditions,
        IReadOnlyList<XElement> streams,
        IReadOnlyList<XElement> powers,
        IReadOnlyList<XElement> spells,
        IReadOnlyList<XElement> complexForms,
        IReadOnlyList<XElement> qualities,
        IReadOnlyList<XElement> gear,
        CharacterCreationMagicResonanceProjectionContext context)
    {
        ArgumentNullException.ThrowIfNull(metatypes);
        ArgumentNullException.ThrowIfNull(traditions);
        ArgumentNullException.ThrowIfNull(streams);
        ArgumentNullException.ThrowIfNull(powers);
        ArgumentNullException.ThrowIfNull(spells);
        ArgumentNullException.ThrowIfNull(complexForms);
        ArgumentNullException.ThrowIfNull(qualities);
        ArgumentNullException.ThrowIfNull(gear);
        ArgumentNullException.ThrowIfNull(context);

        var blockers = new List<string>(context.Blockers);
        CharacterCreationMagicResonanceTalentOption[] talentOptions = ProjectTalents(
            context.PrerequisiteAuthority, qualities, gear, context, blockers);
        CharacterCreationMagicResonanceMetatypeCapability[] metatypeOptions = ProjectMetatypes(
            metatypes, context.MetatypesInputsDigest, blockers,
            context.MysticAdeptPowerPointPolicy?.UsesSeparateMagicAttribute == true);
        CharacterCreationMagicResonanceCatalogOption[] traditionOptions = ProjectCatalog(
            traditions, CharacterCreationMagicResonanceKinds.Tradition,
            context.TraditionsInputsDigest, context.EnabledSourcebooks, blockers);
        CharacterCreationMagicResonanceCatalogOption[] streamOptions = ProjectCatalog(
            streams, CharacterCreationMagicResonanceKinds.Stream,
            context.StreamsInputsDigest, context.EnabledSourcebooks, blockers);
        CharacterCreationMagicResonanceCatalogOption[] powerOptions = ProjectCatalog(
            powers, CharacterCreationMagicResonanceKinds.AdeptPower,
            context.PowersInputsDigest, context.EnabledSourcebooks, blockers, context.ResolveAdeptSkillSource,
            context.PrePurchaseInputs);
        CharacterCreationMagicResonanceCatalogOption[] spellOptions = ProjectCatalog(
            spells, CharacterCreationMagicResonanceKinds.Spell,
            context.SpellsInputsDigest, context.EnabledSourcebooks, blockers);
        CharacterCreationMagicResonanceCatalogOption[] formOptions = ProjectCatalog(
            complexForms, CharacterCreationMagicResonanceKinds.ComplexForm,
            context.ComplexFormsInputsDigest, context.EnabledSourcebooks, blockers);

        string sourceInputsDigest = CharacterCreationMagicResonanceDigest.Compute(new
        {
            Schema = "chummer.sr5.standard_priority_magic_resonance_source_inputs.v1",
            context.PrioritiesInputsDigest,
            context.MetatypesInputsDigest,
            context.TraditionsInputsDigest,
            context.StreamsInputsDigest,
            context.PowersInputsDigest,
            context.SpellsInputsDigest,
            context.ComplexFormsInputsDigest,
            context.QualitiesInputsDigest,
            context.GearInputsDigest,
            context.MysticAdeptPowerPointPolicy
        });
        string gmPolicyDigest = CharacterCreationMagicResonanceDigest.Compute(new
        {
            Schema = "chummer.sr5.standard_priority_magic_resonance_gm_policy.v1",
            Policy = "local-source-profile-no-external-gm-policy",
            context.SettingsProfileId,
            EnabledSourcebooks = context.EnabledSourcebooks
                .OrderBy(item => item, StringComparer.OrdinalIgnoreCase)
                .ToArray()
        });
        string runtimeDigest = CharacterCreationMagicResonanceDigest.Compute(new
        {
            Schema = CharacterCreationMagicResonanceSchemas.RuntimeV1,
            Ruleset = "sr5",
            BuildMethod = CharacterCreationBuildMethods.Priority,
            PriorityTable = "Standard",
            CharacterDocumentMutation = false,
            FinalizationContribution =
                CharacterCreationMagicResonanceSchemas.FinalizationContributionV1,
            CanonicalSourcePayload = "effective-row-digest-bound-no-direct-append",
            AdeptPowerPointBudget = "validated-effective-magic-source-grant-unchanged",
            AdeptPowerRatingLimit = "min-source-maxlevel-or-maxlevels-and-current-magic-not-instance-limit",
            AdeptWay = "source-eligibility-retained-no-discount-applied",
            TalentQualitySources = "effective-qualities-source-order-reference-and-digest-bound",
            TalentGearSources = "independent-effective-gear-name-category-source-order-and-digest-bound",
            MysticAdeptPowerPointPurchase = "effective-profile-explicit-purchase-spell-exchange-global-karma",
            MysticAdeptSeparateMagic = context.MysticAdeptPowerPointPolicy?.UsesSeparateMagicAttribute == true
                ? "metatype-magic-limits-separate-attribute-points-karma-no-pp-purchase-or-exchange"
                : "requires-separate-attribute-allocation-fail-closed",
            Confirmation = "explicit-atomic-auxiliary-cas"
        });
        string[] normalizedBlockers = Normalize(blockers);
        string[] anchors = context.SourceAnchorIds
            .Concat(context.MysticAdeptPowerPointPolicy?.SourceAnchorIds ?? [])
            .Concat(talentOptions.SelectMany(item => item.SourceAnchorIds))
            .Concat(metatypeOptions.SelectMany(item => item.SourceAnchorIds))
            .Concat(traditionOptions.SelectMany(item => item.SourceAnchorIds))
            .Concat(streamOptions.SelectMany(item => item.SourceAnchorIds))
            .Concat(powerOptions.SelectMany(item => item.SourceAnchorIds))
            .Concat(spellOptions.SelectMany(item => item.SourceAnchorIds))
            .Concat(formOptions.SelectMany(item => item.SourceAnchorIds))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(item => item, StringComparer.Ordinal)
            .ToArray();
        var authority = new CharacterCreationMagicResonanceAuthority(
            CharacterCreationMagicResonanceSchemas.AuthorityV1,
            context.SettingsProfileId,
            context.PrerequisiteAuthority.AuthorityDigest,
            sourceInputsDigest,
            context.CustomDataInputsDigest,
            gmPolicyDigest,
            runtimeDigest,
            talentOptions,
            metatypeOptions,
            traditionOptions,
            streamOptions,
            powerOptions,
            spellOptions,
            formOptions,
            anchors,
            normalizedBlockers,
            IsAuthoritative: normalizedBlockers.Length == 0,
            AuthorityDigest: string.Empty)
        {
            MysticAdeptPowerPointPolicy = context.MysticAdeptPowerPointPolicy
        };
        return authority with
        {
            AuthorityDigest = CharacterCreationMagicResonanceDigest.Compute(
                authority with { AuthorityDigest = string.Empty })
        };
    }

    private static CharacterCreationMagicResonanceTalentOption[] ProjectTalents(
        CharacterCreationPrerequisiteAuthority authority,
        IReadOnlyList<XElement> qualities,
        IReadOnlyList<XElement> gear,
        CharacterCreationMagicResonanceProjectionContext context,
        ICollection<string> blockers)
    {
        var result = new List<CharacterCreationMagicResonanceTalentOption>();
        using var sourceWriter = new CatalogXmlWriter();
        foreach (CharacterCreationPriorityOptionProjection priority in authority.Options
                     .Where(item => string.Equals(
                         item.CategoryId, CharacterCreationPriorityCategoryIds.Talent, StringComparison.Ordinal))
                     .OrderBy(item => item.Rank, StringComparer.Ordinal)
                     .ThenBy(item => item.SourceId, StringComparer.Ordinal))
        {
            foreach (CharacterCreationPriorityTalentOptionProjection talent in priority.TalentOptions
                         .OrderBy(item => item.SelectionId, StringComparer.Ordinal))
            {
                var local = new List<string>();
                XElement? raw = null;
                try { raw = XElement.Parse(talent.RawTalentNode, LoadOptions.None); }
                catch (Exception exception) when (exception is System.Xml.XmlException or InvalidOperationException)
                {
                    local.Add(CharacterCreationMagicResonanceBlockers.OptionSemanticsUnsupported);
                }
                string kind = ResolveTalentKind(talent.Value);
                int spells = ReadOptionalNonNegative(raw, "spells", local);
                int forms = ReadOptionalNonNegative(raw, "cfp", local);
                string[] requiredNames = ReadRestriction(raw, "required", "metatype", local);
                string[] requiredCategories = ReadRestriction(raw, "required", "metatypecategory", local);
                string[] forbiddenNames = ReadRestriction(raw, "forbidden", "metatype", local);
                if (raw is null
                    || kind == CharacterCreationMagicResonanceKinds.Unsupported
                    || HasUnsupportedTalentRestriction(raw))
                    local.Add(CharacterCreationMagicResonanceBlockers.TalentUnsupported);

                int magic = talent.Magic.GetValueOrDefault();
                int resonance = talent.Resonance.GetValueOrDefault();
                int depth = talent.Depth.GetValueOrDefault();
                bool tradition = kind is CharacterCreationMagicResonanceKinds.Magician
                    or CharacterCreationMagicResonanceKinds.MysticAdept
                    or CharacterCreationMagicResonanceKinds.AspectedMagician;
                bool stream = kind == CharacterCreationMagicResonanceKinds.Technomancer;
                bool adeptPowers = kind is CharacterCreationMagicResonanceKinds.Adept
                    or CharacterCreationMagicResonanceKinds.MysticAdept;
                bool allowsSpells = kind is CharacterCreationMagicResonanceKinds.Magician
                    or CharacterCreationMagicResonanceKinds.MysticAdept;
                bool allowsForms = kind == CharacterCreationMagicResonanceKinds.Technomancer;
                if ((magic == 0 && kind is (CharacterCreationMagicResonanceKinds.Adept
                        or CharacterCreationMagicResonanceKinds.Magician
                        or CharacterCreationMagicResonanceKinds.MysticAdept
                        or CharacterCreationMagicResonanceKinds.AspectedMagician))
                    || (resonance == 0 && kind == CharacterCreationMagicResonanceKinds.Technomancer)
                    || (depth == 0 && kind == CharacterCreationMagicResonanceKinds.ArtificialIntelligence)
                    || (spells > 0 && !allowsSpells)
                    || (forms > 0 && !allowsForms))
                    local.Add(CharacterCreationMagicResonanceBlockers.TalentUnsupported);
                // This parsed talent is private to this iteration and none of its
                // readers mutate it. Bind references and the final payload to the
                // same serialization instead of writing the whole tree three times.
                string? canonicalTalentXml = raw is null ? null : sourceWriter.Serialize(raw);
                CharacterCreationTalentQualitySource[] grantedQualities = ResolveTalentQualities(
                    canonicalTalentXml, qualities, gear, context, local);
                string[] normalized = Normalize(local);
                var option = new CharacterCreationMagicResonanceTalentOption(
                    new(priority.SourceId, talent.SelectionId, talent.Value),
                    priority.Rank,
                    talent.Name,
                    kind,
                    magic,
                    resonance,
                    depth,
                    spells,
                    forms,
                    kind == CharacterCreationMagicResonanceKinds.Adept ? magic : 0m,
                    tradition,
                    stream,
                    adeptPowers,
                    allowsSpells,
                    allowsForms,
                    requiredNames,
                    requiredCategories,
                    forbiddenNames,
                    talent.PriorityChildNodeDigest,
                    talent.SourceAnchorIds.Concat(grantedQualities.SelectMany(item => item.SourceAnchorIds))
                        .Concat(kind == CharacterCreationMagicResonanceKinds.MysticAdept
                            ? context.MysticAdeptPowerPointPolicy?.SourceAnchorIds ?? [] : [])
                        .Distinct(StringComparer.Ordinal)
                        .OrderBy(item => item, StringComparer.Ordinal).ToArray(),
                    normalized,
                    IsEnabled: normalized.Length == 0);
                if (raw is not null)
                {
                    string canonicalSourceXml = canonicalTalentXml!;
                    option = option with
                    {
                        CanonicalSourceXml = canonicalSourceXml,
                        CanonicalSourceXmlDigest = CharacterCreationMagicResonanceDigest
                            .ComputeUtf8(canonicalSourceXml),
                        GrantedQualitySources = grantedQualities
                    };
                }
                result.Add(option);
            }
        }
        if (result.Count == 0)
            blockers.Add(CharacterCreationMagicResonanceBlockers.AuthorityUnavailable);
        return result.OrderBy(item => item.Rank, StringComparer.Ordinal)
            .ThenBy(item => item.Identity.TalentSelectionId, StringComparer.Ordinal)
            .ToArray();
    }

    private static CharacterCreationTalentQualitySource[] ResolveTalentQualities(
        string? talentXml, IReadOnlyList<XElement> qualities, IReadOnlyList<XElement> gear,
        CharacterCreationMagicResonanceProjectionContext context, ICollection<string> blockers)
    {
        if (talentXml is null || !CharacterCreationTalentQualitySourceRules.TryReadReferences(
                talentXml, out var references))
        {
            blockers.Add(CharacterCreationTalentQualitySourceRules.Unresolved);
            return [];
        }
        var sources = ResolveQualityReferences(references, qualities, gear, context.QualitiesInputsDigest,
            context.GearInputsDigest, context.EnabledSourcebooks, blockers);
        if (!CharacterCreationTalentQualitySourceRules.MatchesTalent(talentXml, sources))
            blockers.Add(CharacterCreationTalentQualitySourceRules.Unresolved);
        return sources;
    }

    // Shared source resolution only: Karma and racial grants must not fabricate
    // a Priority talent node to obtain the same complete quality/gear payloads.
    internal static CharacterCreationTalentQualitySource[] ResolveQualityReferences(
        IReadOnlyList<(string Reference, string Selection)> references,
        IReadOnlyList<XElement> qualities, IReadOnlyList<XElement> gear,
        string qualityInputsDigest, string gearInputsDigest,
        IReadOnlyList<string> enabledSourcebooks, ICollection<string> blockers)
    {
        var sources = new List<CharacterCreationTalentQualitySource>();
        foreach (var (reference, selection) in references)
        {
            bool referenceIsId = Guid.TryParse(reference, out Guid referenceId);
            XElement[] matches = qualities.Where(row => row.Element("name")?.Value == reference
                || (referenceIsId && Guid.TryParse(row.Element("id")?.Value, out Guid id) && id == referenceId))
                .Take(2).ToArray();
            if (matches.Length != 1 || !TryReadGuid(matches[0], "id", out string sourceId)
                || !TryReadScalar(matches[0], "name", out string name)
                || !TryReadScalar(matches[0], "source", out string book)
                || !TryReadScalar(matches[0], "page", out string page))
            {
                blockers.Add(CharacterCreationTalentQualitySourceRules.Unresolved);
                continue;
            }
            string canonicalXml = CanonicalXml(matches[0]);
            CharacterCreationTalentGearSource[] grantedGear = ResolveGrantedGear(canonicalXml, gear,
                gearInputsDigest, enabledSourcebooks, blockers);
            var source = new CharacterCreationTalentQualitySource(reference, selection, sourceId, name, book, page,
                qualityInputsDigest,
                CharacterCreationTalentQualitySourceRules.ComputeSourceNodeDigest(qualityInputsDigest, sourceId, canonicalXml),
                canonicalXml, CharacterCreationMagicResonanceDigest.ComputeUtf8(canonicalXml),
                new[] { $"qualities.xml#quality:{sourceId}" }.Concat(grantedGear.SelectMany(item => item.SourceAnchorIds))
                    .Distinct(StringComparer.Ordinal).OrderBy(item => item, StringComparer.Ordinal).ToArray())
            {
                GrantedGearSources = grantedGear
            };
            if (!CharacterCreationTalentQualitySourceRules.IsValidSource(source))
                blockers.Add(CharacterCreationTalentQualitySourceRules.Unresolved);
            if (!enabledSourcebooks.Contains(book, StringComparer.OrdinalIgnoreCase))
                blockers.Add(CharacterCreationMagicResonanceBlockers.OptionDisabled);
            sources.Add(source);
        }
        if (sources.Count != references.Count
            || sources.Select(item => (item.SourceId, item.ForcedSelection)).Distinct().Count() != sources.Count)
            blockers.Add(CharacterCreationTalentQualitySourceRules.Unresolved);
        return sources.ToArray();
    }

    private static CharacterCreationTalentGearSource[] ResolveGrantedGear(string qualityXml,
        IReadOnlyList<XElement> gear, string gearInputsDigest, IReadOnlyList<string> enabledSourcebooks,
        ICollection<string> blockers)
    {
        if (!CharacterCreationTalentQualitySourceRules.TryReadGearReferences(qualityXml, out var references))
        {
            blockers.Add(CharacterCreationTalentQualitySourceRules.Unresolved);
            return [];
        }
        var result = new List<CharacterCreationTalentGearSource>();
        foreach (var (name, category) in references)
        {
            XElement[] matches = gear.Where(row => row.Element("name")?.Value == name
                && row.Element("category")?.Value == category).Take(2).ToArray();
            if (matches.Length != 1 || !TryReadGuid(matches[0], "id", out string id)
                || !TryReadScalar(matches[0], "source", out string book)
                || !TryReadScalar(matches[0], "page", out string page))
            {
                blockers.Add(CharacterCreationTalentQualitySourceRules.Unresolved);
                continue;
            }
            string xml = CanonicalXml(matches[0]);
            var source = new CharacterCreationTalentGearSource(id, name, category, book, page,
                gearInputsDigest,
                CharacterCreationTalentQualitySourceRules.ComputeGearNodeDigest(gearInputsDigest, id, xml),
                xml, CharacterCreationMagicResonanceDigest.ComputeUtf8(xml), [$"gear.xml#gear:{id}"]);
            if (!CharacterCreationTalentQualitySourceRules.IsValidGearSource(source))
                blockers.Add(CharacterCreationTalentQualitySourceRules.Unresolved);
            if (!enabledSourcebooks.Contains(book, StringComparer.OrdinalIgnoreCase))
                blockers.Add(CharacterCreationMagicResonanceBlockers.OptionDisabled);
            result.Add(source);
        }
        return result.ToArray();
    }

    private static CharacterCreationMagicResonanceMetatypeCapability[] ProjectMetatypes(
        IReadOnlyList<XElement> rows,
        string effectiveDigest,
        ICollection<string> blockers,
        bool separateMagic)
    {
        var result = new List<CharacterCreationMagicResonanceMetatypeCapability>();
        using var sourceWriter = new CatalogXmlWriter();
        foreach (XElement row in rows)
        {
            if (!TryReadGuid(row, "id", out string id)
                || !TryReadScalar(row, "name", out string name)
                || !TryReadScalar(row, "category", out string category))
            {
                blockers.Add(CharacterCreationMagicResonanceBlockers.MetatypePrerequisiteUnresolved);
                continue;
            }
            string anchor = $"metatypes.xml#metatype:{id}";
            CharacterCreationMetatypeAttributeProjection? separateRange = null;
            // AttributeSection.Create copies the metatype MAG limits to MAGAdept.
            // Unresolved expressions cannot authorize a separate allocation.
            if (separateMagic
                && TryReadScalar(row, "magmin", out string minimumText)
                && TryReadScalar(row, "magmax", out string maximumText)
                && TryReadScalar(row, "magaug", out string augmentedText)
                && int.TryParse(minimumText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int minimum)
                && int.TryParse(maximumText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int maximum)
                && int.TryParse(augmentedText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int augmented)
                && minimum >= 0 && maximum >= minimum && augmented >= maximum)
                separateRange = new("MAGAdept", minimum, maximum, augmented);

            result.Add(new(
                id,
                name,
                category,
                [anchor],
                CharacterCreationMagicResonanceDigest.ComputeSourceNodeDigest(
                    "metatype", effectiveDigest, id, sourceWriter.Serialize(row)))
            {
                SeparateMagicAttribute = separateRange
            });
        }
        if (result.Select(item => item.MetatypeSourceId)
            .Distinct(StringComparer.Ordinal).Count() != result.Count)
            blockers.Add(CharacterCreationMagicResonanceBlockers.MetatypePrerequisiteUnresolved);
        return result.OrderBy(item => item.MetatypeName, StringComparer.Ordinal)
            .ThenBy(item => item.MetatypeSourceId, StringComparer.Ordinal)
            .ToArray();
    }

    // Source-row semantics are shared by Priority and Karma; no talent grants or
    // creation budgets are inferred here. The enclosing authority owns those.
    internal static CharacterCreationMagicResonanceCatalogOption[] ProjectCatalog(
        IReadOnlyList<XElement> rows,
        string kind,
        string effectiveDigest,
        IReadOnlyList<string> enabledSourcebooks,
        ICollection<string> blockers,
        Func<string, string?>? resolveAdeptSkillSource = null, bool prePurchaseInputs = false)
    {
        var result = new List<CharacterCreationMagicResonanceCatalogOption>();
        using var sourceWriter = new CatalogXmlWriter();
        foreach (var (row, id, name, source, page, rawSourceXml, canonicalSourceXml) in
                 ReadCatalogRows(rows, sourceWriter, blockers))
        {
            var local = new List<string>();
            if (!enabledSourcebooks.Contains(source, StringComparer.OrdinalIgnoreCase))
                local.Add(CharacterCreationMagicResonanceBlockers.OptionDisabled);
            if (row.Elements().Any(element => element.Name.LocalName is "required" or "forbidden")
                || (kind is (CharacterCreationMagicResonanceKinds.Tradition
                        or CharacterCreationMagicResonanceKinds.Stream)
                    && (row.Element("bonus") is not null
                        || !TryReadScalar(row, "drain", out _)
                        || !CharacterTraditionSpiritFormRules.TryRead(row, out _))))
                local.Add(CharacterCreationMagicResonanceBlockers.OptionSemanticsUnsupported);

            string category = kind switch
            {
                CharacterCreationMagicResonanceKinds.Tradition => "magic-tradition",
                CharacterCreationMagicResonanceKinds.Stream => "resonance-stream",
                CharacterCreationMagicResonanceKinds.AdeptPower => "adept-power",
                CharacterCreationMagicResonanceKinds.Spell => ReadOptionalScalar(row, "category", "uncategorized"),
                CharacterCreationMagicResonanceKinds.ComplexForm => "complex-form",
                _ => "unsupported"
            };
            decimal pointCost = 1m;
            int maximumLevels = 1;
            IReadOnlyList<string> adeptSkillSourceXml = [];
            if (kind == CharacterCreationMagicResonanceKinds.AdeptPower)
            {
                if (!TryReadNonNegativeDecimal(row, "points", out pointCost) || pointCost <= 0m)
                    local.Add(CharacterCreationMagicResonanceBlockers.OptionSemanticsUnsupported);
                if (!CharacterCreationAdeptPowerSourceRules.TryReadMaximumLevels(row, out maximumLevels, out _)
                    || !(prePurchaseInputs
                        ? PrePurchaseAdeptPowerSourceRules.IsUndiscountedPayloadSupported(row)
                        : CharacterCreationAdeptPowerSourceRules.TryBindNamedSkillSources(row,
                            resolveAdeptSkillSource, out adeptSkillSourceXml)))
                    local.Add(CharacterCreationMagicResonanceBlockers.OptionSemanticsUnsupported);
            }
            else if ((kind is CharacterCreationMagicResonanceKinds.Spell
                      or CharacterCreationMagicResonanceKinds.ComplexForm)
                     && row.Element("bonus") is not null)
            {
                local.Add(CharacterCreationMagicResonanceBlockers.OptionSemanticsUnsupported);
            }

            string anchor = $"{FileName(kind)}#{kind}:{id}";
            string[] normalized = Normalize(local);
            result.Add(new(
                CharacterCreationMagicResonanceSchemas.CatalogOptionV1,
                new(kind, id),
                name,
                category,
                pointCost,
                maximumLevels,
                source,
                page,
                CharacterCreationMagicResonanceDigest.ComputeSourceNodeDigest(kind, effectiveDigest, id, rawSourceXml),
                [anchor],
                normalized,
                IsEnabled: normalized.Length == 0)
            {
                DrainExpression = ReadOptionalScalar(row, "drain", string.Empty),
                CanonicalSourceXml = canonicalSourceXml,
                AdeptSkillSourceXml = adeptSkillSourceXml.Count == 0 ? null : adeptSkillSourceXml,
                CanonicalSourceXmlDigest = CharacterCreationMagicResonanceDigest
                    .ComputeUtf8(canonicalSourceXml)
            });
        }
        if (result.Select(item => item.Identity.SourceId)
            .Distinct(StringComparer.Ordinal).Count() != result.Count)
            blockers.Add(CharacterCreationMagicResonanceBlockers.AuthorityUnavailable);
        return result.OrderBy(item => item.Name, StringComparer.Ordinal)
            .ThenBy(item => item.Identity.SourceId, StringComparer.Ordinal)
            .ToArray();
    }

    private readonly record struct CatalogSourceRow(XElement Row, string Id, string Name, string Source, string Page,
        string RawXml, string CanonicalXml);

    private static IEnumerable<CatalogSourceRow> ReadCatalogRows(
        IReadOnlyList<XElement> rows, CatalogXmlWriter writer, ICollection<string> blockers)
    {
        // XElement.Parse allocates a parser and buffers for every catalog row.
        // Parse bounded groups as XML fragments instead. Each fragment still
        // comes from the exact standalone serialization of its current row;
        // namespace/xml:space scopes end with that element. No source, value or
        // authority survives this invocation, and input trees remain untouched.
        var batch = new List<CatalogSourceRow>(32);
        int characters = 0;
        foreach (XElement row in rows)
        {
            if (!TryReadGuid(row, "id", out string id)
                || !TryReadScalar(row, "name", out string name)
                || !TryReadScalar(row, "source", out string source)
                || !TryReadScalar(row, "page", out string page))
            {
                blockers.Add(CharacterCreationMagicResonanceBlockers.AuthorityUnavailable);
                continue;
            }
            string raw = writer.Serialize(row);
            if (batch.Count != 0 && (batch.Count == 32 || raw.Length > 64 * 1024 - characters))
            {
                foreach (var item in ReadCatalogBatch(batch, writer)) yield return item;
                batch.Clear();
                characters = 0;
            }
            batch.Add(new(row, id, name, source, page, raw, string.Empty));
            characters += raw.Length;
        }
        if (batch.Count != 0)
            foreach (var item in ReadCatalogBatch(batch, writer)) yield return item;
    }

    private static IEnumerable<CatalogSourceRow> ReadCatalogBatch(List<CatalogSourceRow> batch, CatalogXmlWriter writer)
    {
        // Bound concatenation to 64 Ki characters. A larger single row uses its
        // original string directly, just as the former per-row parse did.
        using var text = new StringReader(batch.Count == 1 ? batch[0].RawXml : string.Concat(batch.Select(item => item.RawXml)));
        using var reader = XmlReader.Create(text, new XmlReaderSettings
        {
            ConformanceLevel = ConformanceLevel.Fragment,
            IgnoreWhitespace = true,
            // Serialized XElements cannot contain document type declarations.
            DtdProcessing = DtdProcessing.Prohibit
        });
        foreach (var item in batch)
        {
            reader.MoveToContent();
            yield return item with { CanonicalXml = writer.Serialize((XElement)XNode.ReadFrom(reader)) };
        }
    }

    private sealed class CatalogXmlWriter : IDisposable
    {
        private readonly StringWriter _text = new(CultureInfo.InvariantCulture);
        private readonly XmlWriter _writer;

        public CatalogXmlWriter()
        {
            _writer = XmlWriter.Create(_text, new XmlWriterSettings
            {
                OmitXmlDeclaration = true,
                Indent = false,
                ConformanceLevel = ConformanceLevel.Fragment
            });
        }

        public string Serialize(XElement row)
        {
            // Match XElement.ToString(DisableFormatting), including namespace
            // scope, escaping, comments, CDATA and line-ending normalization.
            row.WriteTo(_writer);
            _writer.Flush();
            string result = _text.ToString();
            _text.GetStringBuilder().Clear();
            return result;
        }

        public void Dispose()
        {
            _writer.Dispose();
            _text.Dispose();
        }
    }

    private static string ResolveTalentKind(string value) => value switch
    {
        "Mundane" => CharacterCreationMagicResonanceKinds.Mundane,
        "Adept" => CharacterCreationMagicResonanceKinds.Adept,
        "Magician" => CharacterCreationMagicResonanceKinds.Magician,
        "Mystic Adept" => CharacterCreationMagicResonanceKinds.MysticAdept,
        "Aspected Magician" => CharacterCreationMagicResonanceKinds.AspectedMagician,
        "Technomancer" => CharacterCreationMagicResonanceKinds.Technomancer,
        "A.I." => CharacterCreationMagicResonanceKinds.ArtificialIntelligence,
        _ => CharacterCreationMagicResonanceKinds.Unsupported
    };

    private static bool HasUnsupportedTalentRestriction(XElement talent)
    {
        string[] known =
        [
            "name", "value", "qualities", "specialattribpoints", "magic", "resonance", "depth",
            "spells", "cfp", "skillqty", "skillval", "skilltype", "skillchoices",
            "skillgroupqty", "skillgroupval", "skillgrouptype", "skillgroupchoices",
            "required", "forbidden"
        ];
        if (talent.Elements().Any(element => !known.Contains(element.Name.LocalName, StringComparer.Ordinal)))
            return true;
        return !HasExactRestrictionShape(talent.Element("required"), allowMetatypeCategory: true)
               || !HasExactRestrictionShape(talent.Element("forbidden"), allowMetatypeCategory: false);
    }

    private static bool HasExactRestrictionShape(XElement? restriction, bool allowMetatypeCategory)
    {
        if (restriction is null)
            return true;
        XElement[] oneOf = restriction.Elements("oneof").Take(2).ToArray();
        return !restriction.HasAttributes
               && oneOf.Length == 1
               && !oneOf[0].HasAttributes
               && oneOf[0].Elements().Any()
               && oneOf[0].Elements().All(element =>
                   !element.HasAttributes
                   && !element.HasElements
                   && !string.IsNullOrWhiteSpace(element.Value)
                   && (element.Name.LocalName == "metatype"
                       || allowMetatypeCategory && element.Name.LocalName == "metatypecategory"));
    }

    private static string[] ReadRestriction(
        XElement? talent,
        string container,
        string field,
        ICollection<string> blockers)
    {
        XElement? restriction = talent?.Element(container);
        if (restriction is null)
            return [];
        XElement[] oneOf = restriction.Elements("oneof").Take(2).ToArray();
        if (oneOf.Length != 1)
        {
            blockers.Add(CharacterCreationMagicResonanceBlockers.OptionSemanticsUnsupported);
            return [];
        }
        return oneOf[0].Elements(field).Select(item => item.Value.Trim())
            .Where(item => item.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(item => item, StringComparer.Ordinal)
            .ToArray();
    }

    private static int ReadOptionalNonNegative(XElement? row, string field, ICollection<string> blockers)
    {
        XElement[] values = row?.Elements(field).Take(2).ToArray() ?? [];
        if (values.Length == 0)
            return 0;
        if (values.Length == 1
            && !values[0].HasAttributes
            && !values[0].HasElements
            && int.TryParse(values[0].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
            && value >= 0)
            return value;
        blockers.Add(CharacterCreationMagicResonanceBlockers.OptionSemanticsUnsupported);
        return 0;
    }

    private static bool TryReadGuid(XElement row, string field, out string value)
    {
        value = ReadOptionalScalar(row, field, string.Empty);
        if (!Guid.TryParseExact(value, "D", out Guid id) || id == Guid.Empty)
            return false;
        value = id.ToString("D");
        return true;
    }

    private static string CanonicalXml(XElement row) => XElement.Parse(
        row.ToString(SaveOptions.DisableFormatting), LoadOptions.None).ToString(SaveOptions.DisableFormatting);

    private static bool TryReadScalar(XElement row, string field, out string value)
    {
        XElement[] values = row.Elements(field).Take(2).ToArray();
        value = values.Length == 1 ? values[0].Value : string.Empty;
        return values.Length == 1
               && !values[0].HasAttributes
               && !values[0].HasElements
               && !string.IsNullOrWhiteSpace(value)
               && string.Equals(value, value.Trim(), StringComparison.Ordinal);
    }

    private static string ReadOptionalScalar(XElement row, string field, string fallback) =>
        TryReadScalar(row, field, out string value) ? value : fallback;

    private static bool TryReadNonNegativeDecimal(XElement row, string field, out decimal value)
    {
        value = 0m;
        return TryReadScalar(row, field, out string raw)
               && decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out value)
               && value >= 0m;
    }

    private static bool TryReadPositiveInt(XElement row, string field, out int value)
    {
        value = 0;
        return TryReadScalar(row, field, out string raw)
               && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value)
               && value > 0;
    }

    private static bool TryReadBoolean(XElement row, string field, out bool value)
    {
        value = false;
        return TryReadScalar(row, field, out string raw) && bool.TryParse(raw, out value);
    }

    private static string FileName(string kind) => kind switch
    {
        CharacterCreationMagicResonanceKinds.Tradition => "traditions.xml",
        CharacterCreationMagicResonanceKinds.Stream => "streams.xml",
        CharacterCreationMagicResonanceKinds.AdeptPower => "powers.xml",
        CharacterCreationMagicResonanceKinds.Spell => "spells.xml",
        CharacterCreationMagicResonanceKinds.ComplexForm => "complexforms.xml",
        _ => "unknown.xml"
    };

    private static string[] Normalize(IEnumerable<string> blockers) => blockers
        .Where(item => !string.IsNullOrWhiteSpace(item))
        .Distinct(StringComparer.Ordinal)
        .OrderBy(item => item, StringComparer.Ordinal)
        .ToArray();
}
