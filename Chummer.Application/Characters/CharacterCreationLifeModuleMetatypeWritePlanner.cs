using System.Xml;
using System.Xml.Linq;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Rulesets;

namespace Chummer.Application.Characters;

/// <summary>
/// Source-admitted racial contribution to a whole Life Modules runner. This is
/// not a Karma quote, a talent choice or a partial workspace write. The finalizer
/// must still compose attributes, purchases, finances and lifecycle atomically.
/// </summary>
internal static partial class CharacterCreationLifeModuleMetatypeWritePlanner
{
    internal static CharacterCreationLifeModuleMetatypeWritePlanResult Build(
        WorkspaceStoredDocument workspace, CharacterCreationFoundationDraftLedger draft,
        CharacterCreationFoundationSequenceWritePlan effects, CharacterCreationLegalOption expectedMetatype,
        ICharacterSourceDataContext context)
        => BuildCore1958(workspace, draft, effects, expectedMetatype, context, requireFinished: true);

    internal static CharacterCreationLifeModuleMetatypeWritePlanResult ObserveCurrent1958(
        WorkspaceStoredDocument workspace, CharacterCreationFoundationDraftLedger draft,
        CharacterCreationFoundationSequenceWritePlan effects, CharacterCreationLegalOption expectedMetatype,
        ICharacterSourceDataContext context)
        => BuildCore1958(workspace, draft, effects, expectedMetatype, context, requireFinished: false);

    private static CharacterCreationLifeModuleMetatypeWritePlanResult BuildCore1958(
        WorkspaceStoredDocument workspace, CharacterCreationFoundationDraftLedger draft,
        CharacterCreationFoundationSequenceWritePlan effects, CharacterCreationLegalOption expectedMetatype,
        ICharacterSourceDataContext context, bool requireFinished)
    {
        try
        {
            if (workspace.Document.RulesetId != RulesetDefaults.Sr5
                || workspace.Id != draft.WorkspaceId || draft.CharacterEffectsApplied
                || requireFinished && !draft.ModuleSelectionFinished
                || effects.Semantics != (requireFinished ? "life-module-full-effect-graph/v1" : "life-module-current-effect-observation/v1")
                || draft.DraftDigest != CharacterCreationFoundationDraftLedgerIntegrity.ComputeDigest(draft)
                || draft.BaseRawCharacterXmlDigest != CharacterCreationFoundationDraftLedgerIntegrity.ComputeRawCharacterXmlDigest(workspace.Document.Content)
                || effects.WorkspaceId != workspace.Id || effects.DraftDigest != draft.DraftDigest
                || effects.DraftRevision != draft.DraftRevision || effects.RawCharacterXmlDigest != draft.BaseRawCharacterXmlDigest
                || effects.SourceDigest != draft.SourceDigest
                || effects.PlanDigest != CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(effects with { PlanDigest = string.Empty })
                || !context.TryResolveCreationMetatypeCatalog(out var catalog) || !catalog.IsAuthoritative
                || catalog.Blockers.Count != 0 || !catalog.SourceContext.IsAuthoritative || catalog.SourceContext.Blockers.Count != 0
                || !CharacterCreationFoundationDraftLedgerIntegrity.IsCanonicalDigest(catalog.SourceContext.AuthorityDigest)
                || CharacterCreationMetatypeSelectionRules.Resolve(catalog, draft.RequestedMetatype, draft.MetatypeIdentity)
                    is not { IsEnabled: true, Blockers.Count: 0, GrantedQualities.Count: <= 32 } metatype
                || !CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(
                    CharacterCreationFoundationService.MapMetatypeOption(metatype), expectedMetatype)
                || metatype.ParentMetatypeLabel != draft.ParentMetatypeLabel
                || !context.TryResolveCreationLifeModuleMetatypeSources(metatype.MetatypeIdentity ?? new(metatype.OptionId), out var sources)
                || sources.Count != metatype.GrantedQualities.Count
                || sources.Any(source => !CharacterCreationTalentQualitySourceRules.IsValidSource(source))
                || sources.Select(source => source.SourceId).Distinct(StringComparer.Ordinal).Count() != sources.Count)
                return Failed(CharacterCreationFoundationBlockers.FinalizationEffectLedgerConflict);

            XElement root = XDocument.Parse(workspace.Document.Content).Root ?? throw new InvalidDataException();
            if (root.Name != "character" || root.Elements("buildmethod").Count() != 1
                || root.Element("buildmethod")!.Value != CharacterCreationBuildMethods.LifeModules
                || root.Elements("created").Count() != 1 || !bool.TryParse(root.Element("created")!.Value, out bool created) || created
                || root.Elements("qualities").Count() > 1 || root.Elements("improvements").Count() > 1)
                return Failed(CharacterCreationFoundationBlockers.CharacterDocumentInvalid);
            var existing = root.Element("qualities")?.Elements("quality").Select(item => new XElement(item)).ToArray() ?? [];
            var planned = effects.QualityXml.Select(xml => XElement.Parse(xml)).ToArray();
            var occupiedSourceIds = existing.Concat(planned).Select(item => item.Element("sourceid")?.Value ?? string.Empty)
                .Where(value => value.Length > 0).ToHashSet(StringComparer.Ordinal);
            if (sources.Any(source => occupiedSourceIds.Contains(source.SourceId)))
                return Failed(CharacterCreationFoundationBlockers.PendingDraftConflict);

            string seed = CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(new
            { Semantics = "life-module-racial-contribution/v1", draft.DraftDigest, effects.PlanDigest,
                Metatype = metatype, CatalogContext = catalog.SourceContext, Sources = sources });
            var qualities = new List<XElement>();
            var improvements = new List<XElement>();
            var gear = new List<(XElement Saved, CharacterCreationTalentGearSource Source)>();
            var flags = new HashSet<string>(StringComparer.Ordinal);
            CharacterCreationCentaurBiologyPlan10691? centaur = null;
            bool isCentaur = metatype.OptionId == CharacterCreationCentaurNaturalWeapon10680.MetatypeId;
            if (isCentaur)
            {
                if (!TryCentaur10691(context, seed, metatype, sources, out centaur, out var biology))
                    return Failed(CharacterCreationFoundationBlockers.FinalizationEffectUnsupported);
                qualities.AddRange(biology!.Element("qualities")!.Elements());
                improvements.AddRange(biology.Element("improvements")!.Elements());
                flags.UnionWith(["magenabled", "critter"]);
            }
            XElement[] critterPowers = [];
            if (CharacterCreationLifeModulePixie9115.IsPixie(metatype))
            {
                if (!CharacterCreationLifeModulePixie9115.TryCompilePowers(metatype, seed, out critterPowers, out var links))
                    return Failed(CharacterCreationFoundationBlockers.FinalizationEffectUnsupported);
                flags.UnionWith(["magenabled", "critter"]);
                improvements.AddRange(CharacterCreationLifeModulePixie9115.InnateEffects(metatype));
                improvements.AddRange(links);
            }
            bool isSasquatch = metatype.OptionId == CharacterCreationSasquatch10724.MetatypeId;
            XElement? sasquatch = null;
            if (isSasquatch)
            {
                if (!CharacterCreationSasquatch10724.TryBuild(context, seed, out var plan10724) || plan10724 is null
                    || !CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(metatype with { IsEnabled = false,
                        Blockers = [CharacterCreationMetatypeCatalogBlockers.SpecialSemanticsUnsupported] }, plan10724.Species.Metatype)
                    || sources is not [var uneducated] || uneducated.SourceId != plan10724.QualitySource.SourceId.ToString("D")
                    || !XNode.DeepEquals(XElement.Parse(uneducated.CanonicalSourceXml), XElement.Parse(plan10724.QualitySource.SourceXml))
                    || !CharacterCreationSasquatch10724.TryConsume(context, seed, plan10724, out sasquatch))
                    return Failed(CharacterCreationFoundationBlockers.FinalizationEffectUnsupported);
                qualities.AddRange(sasquatch!.Element("qualities")!.Elements());
                improvements.AddRange(sasquatch.Element("improvements")!.Elements());
                flags.UnionWith(["magenabled", "critter"]);
            }
            if (!isCentaur && !isSasquatch && metatype.BaseBonuses is { } bonuses)
            {
                if (bonuses.Armor < 0 || bonuses.Reach < 0 || bonuses.LifestyleCostPercent < 0)
                    return Failed(CharacterCreationFoundationBlockers.FinalizationEffectUnsupported);
                foreach (var (type, value, unique) in new[]
                {
                    ("Armor", bonuses.Armor, "group0"), ("Reach", bonuses.Reach, string.Empty),
                    ("LifestyleCost", bonuses.LifestyleCostPercent, string.Empty)
                })
                    if (value != 0) improvements.Add(CharacterCreationAwakenedLegacyProjector.Improvement(
                        type, string.Empty, metatype.MetatypeIdentity?.ParentMetatypeOptionId ?? metatype.OptionId, "Metatype", value, unique));
            }
            if (!isCentaur && !isSasquatch && (metatype.MetatypeIdentity is not null || CharacterCreationLifeModulePixie9115.IsPixie(metatype)))
            {
                if (!CharacterCreationLifeModuleRacialGrants8590.TryProject(metatype, sources, seed,
                    out var racialQualities, out var racialEffects))
                    return Failed(CharacterCreationFoundationBlockers.FinalizationEffectUnsupported);
                qualities.AddRange(racialQualities); improvements.AddRange(racialEffects);
            }
            else if (!isCentaur && !isSasquatch) for (int index = 0; index < sources.Count; index++)
            {
                var source = sources[index];
                var declaration = metatype.GrantedQualities[index];
                var definition = XElement.Parse(source.CanonicalSourceXml);
                if (source.Name != declaration.Name || source.Reference != declaration.Name || source.ForcedSelection != string.Empty
                    || !string.Equals(definition.Element("category")?.Value, declaration.Polarity, StringComparison.OrdinalIgnoreCase))
                    return Failed(CharacterCreationFoundationBlockers.FinalizationEffectLedgerConflict);
                string id = CharacterCreationFinalizationProjector.StableGuid($"life-module-racial:{seed}:{source.SourceId}").ToString("D");
                string extra = CharacterCreationAwakenedLegacyProjector.CompileBonus(definition.Element("bonus"),
                    string.Empty, [], source, id, flags, improvements, gear,
                    retainUnresolvedDefensePenalty: metatype.MetatypeIdentity?.MetavariantOptionId is not null);
                if (!CharacterCreationLegacySourceProjector.TryBuildGrantedQualityInstance(source, id, extra, "Metatype", out var saved))
                    return Failed(CharacterCreationFoundationBlockers.FinalizationEffectUnsupported);
                qualities.Add(saved);
            }
            var other = new XElement("character", new XElement("qualities", existing.Concat(planned)));
            foreach (var source in sources)
                if (isCentaur || isSasquatch)
                    CharacterCreationBiologicalMetatype10724.CheckRestrictions(metatype, source, other, qualities, flags);
                else if (metatype.MetatypeIdentity is not null || CharacterCreationLifeModulePixie9115.IsPixie(metatype))
                    CharacterCreationLifeModuleRacialGrants8590.CheckRestrictions(metatype, source, other, qualities, flags);
                else
                    CharacterCreationAwakenedLegacyProjector.CheckRestrictions(XElement.Parse(source.CanonicalSourceXml), other, qualities, flags);
            // Reverse restrictions matter too: a module quality cannot silently
            // forbid a racial grant simply because the module plan was made first.
            if (!context.TryResolveCreationFoundationEffectSources(out var effectSources) || effectSources is null
                || !effectSources.TryCreateAuthorities(out _, out var qualityAuthority, out _, out var effectContextDigest)
                || effectContextDigest != effects.SourceContextDigest || qualityAuthority is null)
                return Failed(CharacterCreationFoundationBlockers.FinalizationEffectLedgerConflict);
            foreach (var plannedQuality in planned.Where(item => item.Element("qualitysource")?.Value != "LifeModule"))
            {
                if (!qualityAuthority.TryResolveExact(plannedQuality.Element("name")!.Value, out var binding)
                    || binding!.SourceId != plannedQuality.Element("sourceid")?.Value
                    || !qualityAuthority.TryGetDefinition(binding, out var definition, out _) || definition is null)
                    return Failed(CharacterCreationFoundationBlockers.FinalizationEffectLedgerConflict);
                // The group writer already checked the quality against its full
                // module graph; add the racial grants without mutating that graph.
                CharacterCreationAwakenedLegacyProjector.CheckRestrictions(definition, other, qualities, flags,
                    checkRequiredQualities: true);
            }

            if (!context.TryResolveCreationMetatypeCatalog(out var finalCatalog)
                || !CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(catalog, finalCatalog)
                || !context.TryResolveCreationLifeModuleMetatypeSources(metatype.MetatypeIdentity ?? new(metatype.OptionId), out var finalSources)
                || !CharacterCreationFoundationDraftLedgerIntegrity.CanonicallyEquals(sources, finalSources))
                return Failed(CharacterCreationFoundationBlockers.SourceDigestConflict);
            var plan = new CharacterCreationLifeModuleMetatypeWritePlan(requireFinished ? "life-module-racial-contribution/v1"
                : "life-module-current-racial-observation/v1",
                draft.DraftDigest, effects.PlanDigest, metatype, catalog.SourceContext, sources,
                qualities.Select(item => item.ToString(SaveOptions.DisableFormatting)).ToArray(),
                improvements.Select(item => item.ToString(SaveOptions.DisableFormatting)).ToArray(),
                gear.Select(item => item.Saved.ToString(SaveOptions.DisableFormatting)).ToArray(),
                flags.Order(StringComparer.Ordinal).ToArray(), string.Empty)
            {
                CentaurWeaponXml10691 = centaur is null ? null : [centaur.NaturalWeapon.WeaponXml],
                CentaurPowerXml10691 = centaur?.NaturalWeapon.PowerXml,
                CritterPowerXml9115 = critterPowers.Length == 0 ? null
                : critterPowers.Select(item => item.ToString(SaveOptions.DisableFormatting)).ToArray(),

                SasquatchWeaponXml10724 = sasquatch?.Element("weapons")!.Elements().Select(e => e.ToString(SaveOptions.DisableFormatting)).ToArray(),
                SasquatchPowerXml10724 = sasquatch?.Element("critterpowers")!.Elements().Select(e => e.ToString(SaveOptions.DisableFormatting)).ToArray()
            };
            return new(plan with { PlanDigest = CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(plan) }, []);
        }
        catch (Exception error) when (error is XmlException or ArgumentException or InvalidOperationException
            or InvalidDataException or OverflowException or FormatException)
        {
            return Failed(CharacterCreationFoundationBlockers.FinalizationEffectUnsupported);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return Failed(CharacterCreationFoundationBlockers.FinalizationRuntimeAuthorityRequired);
        }
    }

    private static CharacterCreationLifeModuleMetatypeWritePlanResult Failed(string blocker) => new(null, [blocker]);
}

internal sealed record CharacterCreationLifeModuleMetatypeWritePlanResult(CharacterCreationLifeModuleMetatypeWritePlan? Plan,
    IReadOnlyList<string> Blockers);
