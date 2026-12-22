using System.Globalization;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;

namespace Chummer.Infrastructure.Xml;

public sealed partial class FileSystemCharacterSourceDataResolver
{
    private sealed partial class SourceDataContext
    {
        public bool TryResolveCreationPhysicalInitiative886(CharacterCreationPrerequisiteDraft draft,
            out CharacterCreationPhysicalInitiativeAuthority? result)
        {
            result = null;
            using var read = _sourceInputs.Enter();
            if (_sourceInputs.CreationSourceExecutionSchema != CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4
                || draft.HeritageSelection is not { } heritage
                || !TryResolveCreationPrerequisiteAuthority(out var prerequisite)
                || !CharacterCreationPrerequisiteService.TryExecuteSourceSelection718(prerequisite, draft, out _)
                || !TryResolveCreationMetatypeCatalog(out var catalog) || !catalog.IsAuthoritative
                || !TryHasSelectedCustomDataInputFor(_customDirectories, SettingsFile, out bool custom) || custom
                || !NoOverlayForSource(SettingsFile)
                || !TryResolveTarget(SettingsFile, ["settings"], "setting", _settingsProfileId, string.Empty, out var profile)
                || profile is null || !CreationScalar886(profile, "maxinitiativedice", out int maximum)
                || maximum < 0 || !CreationScalar886(profile, "mininitiativedice", out int minimum)
                || !TryResolveInitiativeMetatypeSource886(heritage.MetatypeSourceId, out var node)
                || node is null
                || node.DescendantNodes().OfType<XProcessingInstruction>().Any()
                || catalog.SourceContext.SettingsProfileId != draft.SettingsProfileId
                || !TryResolveCreationEffectivePolicy(out var inventory) || inventory is null
                || inventory.Sources.Where(s => s.Kind == CharacterCreationPolicySourceKind.Rules && s.SourceId == "metatypes").ToArray() is not [var metatypeSource]
                || _sourceInputs.HasSourceDrift) return false;
            CharacterCreationMetatypeOptionProjection option;
            if (heritage.MetavariantSourceId is not null)
            {
                if (!TryProjectPriorityHeritage718(node, heritage, out _, out option)
                    || catalog.SourceContext.MinimumInitiativeDiceFallback != minimum) return false;
                option = option with { Initiative = option.Initiative with { MinimumDiceFallback = minimum } };
            }
            else
            {
                if (heritage.MetavariantName is not null || RawSource718(node) != heritage.MetatypeSourceNodeDigest)
                    return false;
                var matches = catalog.Options.Where(o => o.OptionId == heritage.MetatypeSourceId).ToArray();
                if (matches is [var standard])
                    option = standard;
                else
                {
                    if (matches.Length != 0 || catalog.SourceContext.MinimumInitiativeDiceFallback != minimum
                        || !TryResolveStandardRacialSource(node, heritage, out option)) return false;
                    option = option with { Initiative = option.Initiative with { MinimumDiceFallback = minimum } };
                }
            }
            if (!option.IsEnabled || option.Blockers.Count != 0 || option.Initiative.MinimumDiceFallback != minimum) return false;
            // Weight/armor encumbrance is a separate consumer; never silently substitute zero.
            var encumbrance = profile.Elements("doencumbrancepenaltywoundmodifier").ToArray();
            if (encumbrance.Length != 0 && (encumbrance is not [var flag] || flag.HasAttributes || flag.HasElements
                || !bool.TryParse(flag.Value, out bool enabled) || enabled)) return false;
            result = new("sr5", CharacterCreationPhysicalInitiativeAuthority.SemanticsV1, _settingsProfileId,
                _rawProfileInputsDigest, draft.DraftDigest, heritage.MetatypeSourceId, heritage.MetatypeSourceNodeDigest,
                $"source:{metatypeSource.Kind}:{metatypeSource.Order}", metatypeSource.ContentDigest!, option.Initiative, maximum);
            return true;
        }

        // The legacy Priority catalog omits base Dwarf and Troll. Only when
        // there was no catalog match, reproject the exact source that the
        // prerequisite admitted. A disabled or ambiguous row cannot fall back.
        private bool TryResolveStandardRacialSource(XElement node, CharacterCreationPriorityHeritageSelection heritage,
            out CharacterCreationMetatypeOptionProjection option)
        {
            option = null!;
            return _sourceInputs.CreationSourceExecutionSchema == CharacterCreationCompletionReviewSchemas.RuleSourceExecutionV4
                && _buildMethod is CharacterCreationBuildMethods.Priority or CharacterCreationBuildMethods.SumToTen
                && heritage is { MetavariantSourceId: null, MetavariantName: null, MetatypeName: "Dwarf" or "Troll",
                    HalvesNormalAttributePoints: false }
                && RawSource718(node) == heritage.MetatypeSourceNodeDigest
                && !node.DescendantNodes().OfType<XProcessingInstruction>().Any()
                && CharacterCreationMetatypeCatalogProjector.TryProjectPriorityRacialOption(node,
                    _enabledSourcebooks.ToArray(), out option, _sourceInputs.CreationSourceExecutionSchema)
                && option.OptionId == heritage.MetatypeSourceId && option.Label == heritage.MetatypeName
                && option.Attributes.SequenceEqual(heritage.Attributes) && option.Movement == heritage.Movement
                && option.BaseBonuses == heritage.BaseBonuses;
        }

        private bool TryResolveInitiativeMetatypeSource886(string sourceId, out XElement? source)
        {
            // First enforce eligibility using the selected-book view. That view
            // may remove disabled descendant variants, so it is not the original
            // metatype occurrence whose digest the prerequisite captured.
            if (!TryResolveTarget("metatypes.xml", ["metatypes"], "metatype", sourceId,
                    string.Empty, out source) || source is null) return false;
            if (!_sourceInputs.Sourcebooks800 || _readingSourcebooks800) return true;
            bool previous = _readingSourcebooks800;
            try
            {
                _readingSourcebooks800 = true;
                return TryResolveTarget("metatypes.xml", ["metatypes"], "metatype", sourceId,
                    string.Empty, out source) && source is not null;
            }
            finally { _readingSourcebooks800 = previous; }
        }

        private static bool CreationScalar886(XElement parent, string field, out int value)
        {
            value = 0;
            return parent.Elements(field).ToArray() is [var node] && !node.HasAttributes && !node.HasElements
                && !node.Nodes().OfType<XProcessingInstruction>().Any()
                && int.TryParse(node.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }
    }
}
