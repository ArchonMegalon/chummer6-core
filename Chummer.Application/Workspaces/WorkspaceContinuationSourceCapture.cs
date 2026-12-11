using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Application.LifeModules;
using Chummer.Contracts.Characters;
using Chummer.Contracts.LifeModules;

namespace Chummer.Application.Workspaces;

/// <summary>
/// Current, source-only inputs for evaluating one continuation candidate. This
/// capture is neither historical execution evidence nor permission to persist.
/// Every returned DTO is an independent copy; no query can reach live sources.
/// </summary>
internal sealed class WorkspaceContinuationSourceCapture
{
    private readonly string _characterXml;
    private readonly Captured<CharacterCreationSourceProfileAuthority> _profile;
    private readonly Captured<AttributePolicySource> _attributePolicy;
    private readonly Captured<KarmaTalentsSource> _karmaTalents;
    private readonly Captured<KarmaSkillsPolicySource> _karmaSkillsPolicy;
    private readonly Captured<KarmaGrantSources>? _karmaGrantSources;
    private readonly Captured<KarmaSkillsPolicySource> _prioritySkillKarmaPolicy;
    private readonly Captured<EffectivePolicySource> _effectivePolicy;
    private readonly Captured<CharacterCreationLoadoutAuthority> _loadout;
    private readonly Captured<LoadoutLegalitySource> _loadoutLegality;
    private readonly Captured<SkillsCatalogSource> _skillsCatalog;
    private readonly Captured<CharacterCreationMetatypeCatalogAuthority> _metatypes;
    private readonly Captured<CharacterCreationPrerequisiteAuthority> _prerequisite;
    private readonly Captured<CharacterCreationSkillsAuthority> _skills;
    private readonly Captured<CharacterCreationQualitiesAuthority> _qualities;
    private readonly string? _qualityPrerequisiteDigest;
    private readonly Captured<CharacterCreationQualitiesAuthority> _contextualQualities;
    private readonly Captured<CharacterCreationMagicResonanceAuthority> _magic;
    private readonly Captured<CharacterCreationResourcesAuthority> _resources;
    private readonly Captured<CharacterCreationGearAuthority> _gear;
    private readonly Captured<CharacterCreationLifestylesAuthority> _lifestyles;
    private readonly Captured<ContactsPolicySource> _contactsPolicy;
    private readonly Captured<CarryoverPolicySource> _carryoverPolicy;
    private readonly string? _lifestyleBasisXml;
    private readonly Captured<CharacterCreationLifestylesAuthority> _pendingLifestyles;
    private readonly Captured<ReputationSource> _reputation;
    private readonly FrozenLifeModulesCatalog _lifeModules;

    private WorkspaceContinuationSourceCapture(ICharacterSourceDataContext source,
        string characterXml, ILifeModulesCatalogService lifeModules,
        CharacterCreationPrerequisiteDraft? qualityPrerequisite,
        WorkspaceStoredDocument? workspace, ICharacterSourceDataResolver? resolver,
        bool includeCompletionInputs)
    {
        _characterXml = characterXml;
        _profile = Capture(source.TryResolveCreationSourceProfile, CharacterCreationSourceProfileAuthority.Unavailable);
        _profile.Read(out var profile);
        _attributePolicy = Capture((out AttributePolicySource result) =>
        {
            bool resolved = source.TryResolveCreationAttributePolicy(out var policy);
            if (resolved && policy is null)
                throw new InvalidDataException("Resolved attribute policy is missing.");
            result = new(policy);
            return resolved;
        }, new AttributePolicySource(null));
        _karmaTalents = Capture((out KarmaTalentsSource result) =>
        {
            bool resolved = source.TryResolveCreationKarmaTalents(out var catalog);
            if (resolved && catalog is null)
                throw new InvalidDataException("Resolved Karma talents are missing.");
            result = new(catalog);
            return resolved;
        }, new KarmaTalentsSource(null));
        _karmaSkillsPolicy = Capture((out KarmaSkillsPolicySource result) =>
        {
            bool resolved = source.TryResolveCreationKarmaSkillsPolicy(out var policy);
            if (resolved && policy is null)
                throw new InvalidDataException("Resolved Karma skills policy is missing.");
            result = new(policy);
            return resolved;
        }, new KarmaSkillsPolicySource(null));
        _prioritySkillKarmaPolicy = includeCompletionInputs ? Capture((out KarmaSkillsPolicySource result) =>
        {
            bool resolved = source.TryResolveCreationPrioritySkillKarmaPolicy(out var policy);
            if (resolved && policy is null)
                throw new InvalidDataException("Resolved Priority skill Karma policy is missing.");
            result = new(policy);
            return resolved;
        }, new KarmaSkillsPolicySource(null)) : new(false, new KarmaSkillsPolicySource(null));
        _effectivePolicy = includeCompletionInputs ? Capture((out EffectivePolicySource result) =>
        {
            bool resolved = source.TryResolveCreationEffectivePolicy(out var policy);
            if (resolved && policy is null)
                throw new InvalidDataException("Resolved effective policy is missing.");
            result = new(policy);
            return resolved;
        }, new EffectivePolicySource(null)) : new(false, new EffectivePolicySource(null));
        _loadout = includeCompletionInputs
            ? Capture(source.TryResolveCreationLoadoutAuthority, CharacterCreationLoadoutAuthority.Unavailable)
            : new(false, CharacterCreationLoadoutAuthority.Unavailable);
        _loadoutLegality = includeCompletionInputs ? Capture((out LoadoutLegalitySource result) =>
        {
            bool resolved = source.TryResolveCreationLoadoutLegalityPolicy(out var policy);
            if (resolved && policy is null)
                throw new InvalidDataException("Resolved loadout legality policy is missing.");
            result = new(policy);
            return resolved;
        }, new LoadoutLegalitySource(null)) : new(false, new LoadoutLegalitySource(null));
        // Completion needs native source-load order as well as Priority's sorted
        // authority. Freeze the actual catalog in the same source observation.
        _skillsCatalog = !_profile.Resolved || profile.BuildMethod != CharacterCreationBuildMethods.Karma
            && !(includeCompletionInputs && profile.BuildMethod is
                CharacterCreationBuildMethods.Priority or CharacterCreationBuildMethods.SumToTen)
            ? new(false, new SkillsCatalogSource(null))
            : Capture((out SkillsCatalogSource result) =>
        {
            bool resolved = source.TryResolveCreationSkillsCatalog(out var catalog);
            if (resolved && catalog is null)
                throw new InvalidDataException("Resolved skills catalog is missing.");
            result = new(catalog);
            return resolved;
        }, new SkillsCatalogSource(null));
        // Saved Karma skills are repriced with the selected racial/talent grants.
        // Resolve these from current sources, never from the imported quote, and
        // bind the frozen result to exactly the selection being reviewed.
        if (workspace?.Document.AuxiliaryState.CharacterCreationKarmaMetatypeDecisions?.LastOrDefault()
            is { Quote.Skills: not null } decision && decision.Command.TalentOptionId is { } talentId)
        {
            string metatypeId = decision.Command.MetatypeOptionId;
            _karmaGrantSources = Capture((out KarmaGrantSources result) =>
            {
                bool resolved = source.TryResolveCreationKarmaGrantSources(metatypeId, talentId,
                    out var racial, out var talent);
                if (resolved && racial is null)
                    throw new InvalidDataException("Resolved Karma racial grants are missing.");
                result = new(metatypeId, talentId, racial, talent);
                return resolved;
            }, new KarmaGrantSources(metatypeId, talentId, [], null));
        }
        _metatypes = Capture(source.TryResolveCreationMetatypeCatalog, CharacterCreationMetatypeCatalogAuthority.Unavailable);
        _prerequisite = Capture(source.TryResolveCreationPrerequisiteAuthority, CharacterCreationPrerequisiteAuthority.Unavailable);
        _skills = Capture(source.TryResolveCreationSkillsAuthority, CharacterCreationSkillsAuthority.Unavailable);
        _qualities = Capture(source.TryResolveCreationQualitiesAuthority, CharacterCreationQualitiesAuthority.Unavailable);
        // The pending prerequisite lives in auxiliary state, not in character XML.
        // Freeze its complete bytes before asking the live source for anatomy;
        // neither a claimed draft hash nor a later caller can substitute a choice.
        CharacterCreationPrerequisiteDraft? frozenPrerequisite = qualityPrerequisite is null ? null
            : JsonSerializer.SerializeToElement(qualityPrerequisite).Deserialize<CharacterCreationPrerequisiteDraft>()
                ?? throw new InvalidDataException("Missing quality prerequisite capture.");
        _qualityPrerequisiteDigest = frozenPrerequisite is null ? null
            : CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(frozenPrerequisite);
        _contextualQualities = frozenPrerequisite is null
            ? new(false, CharacterCreationQualitiesAuthority.Unavailable)
            : Capture((out CharacterCreationQualitiesAuthority result) =>
                source.TryResolveCreationQualitiesAuthority(frozenPrerequisite, out result),
                CharacterCreationQualitiesAuthority.Unavailable);
        _magic = Capture(source.TryResolveCreationMagicResonanceAuthority, CharacterCreationMagicResonanceAuthority.Unavailable);
        _resources = Capture(source.TryResolveCreationResourcesAuthority, CharacterCreationResourcesAuthority.Unavailable);
        _gear = Capture(source.TryResolveCreationGearAuthority, CharacterCreationGearAuthority.Unavailable);
        _lifestyles = Capture(source.TryResolveCreationLifestylesAuthority, CharacterCreationLifestylesAuthority.Unavailable);
        bool pendingPurchases = workspace?.Document.AuxiliaryState is { } auxiliary
            && (auxiliary.CharacterCreationContactsDraft is not null
                || auxiliary.CharacterCreationLifestylesDraft is not null);
        _contactsPolicy = pendingPurchases || includeCompletionInputs ? Capture((out ContactsPolicySource result) =>
        {
            bool resolved = source.TryResolveCreationContactsPolicy(out var policy);
            if (resolved && policy is null)
                throw new InvalidDataException("Resolved contact policy is missing.");
            result = new(policy);
            return resolved;
        }, new ContactsPolicySource(null)) : new(false, new ContactsPolicySource(null));
        _carryoverPolicy = pendingPurchases || includeCompletionInputs ? Capture((out CarryoverPolicySource result) =>
        {
            bool resolved = source.TryResolveCreationCarryoverPolicy(out var policy);
            if (resolved && policy is null)
                throw new InvalidDataException("Resolved carryover policy is missing.");
            result = new(policy);
            return resolved;
        }, new CarryoverPolicySource(null)) : new(false, new CarryoverPolicySource(null));
        _pendingLifestyles = new(false, CharacterCreationLifestylesAuthority.Unavailable);
        if (workspace?.Document.AuxiliaryState.CharacterCreationLifestylesDraft is not null
            && _contactsPolicy.Read(out var contacts) && contacts.Policy is not null
            && _carryoverPolicy.Read(out var carryover) && carryover.Policy is not null)
        {
            // Pending purchases use the confirmed draft graph, not the still-empty
            // raw character. Admit one exact derived XML input, never an arbitrary
            // caller XML or a live resolver fallback during domain evaluation.
            var inputs = CharacterCreationContactsDraftRules.Create(workspace, contacts.Policy, carryover.Policy, []);
            if (inputs is not null
                && CharacterCreationContactsDraftRules.TryProject(workspace, inputs, out var basis)
                && basis is not null)
            {
                _lifestyleBasisXml = basis.Content;
                var basisContext = resolver?.TryCreateContext(_lifestyleBasisXml);
                if (basisContext is not null)
                    _pendingLifestyles = Capture(basisContext.TryResolveCreationLifestylesAuthority,
                        CharacterCreationLifestylesAuthority.Unavailable);
            }
        }
        _reputation = Capture((out ReputationSource result) =>
        {
            bool resolved = source.TryResolveCareerReputationSettings(out var settings, out string rawRuleState);
            result = new(settings, rawRuleState);
            if (resolved && (settings is null || string.IsNullOrEmpty(rawRuleState)))
                throw new InvalidDataException("Resolved reputation source is incomplete.");
            return resolved;
        }, new ReputationSource(new(false), string.Empty));
        _lifeModules = FrozenLifeModulesCatalog.Capture(lifeModules, _profile.Resolved, profile.EnabledSourcebooks);
        Digest = CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(new
        {
            Semantics = "chummer.workspace-continuation-source-capture/v2",
            RawCharacterXmlDigest = CharacterCreationFoundationDraftLedgerIntegrity.ComputeRawCharacterXmlDigest(characterXml),
            Profile = _profile, AttributePolicy = _attributePolicy, Metatypes = _metatypes, Prerequisite = _prerequisite,
            KarmaTalents = _karmaTalents, KarmaSkillsPolicy = _karmaSkillsPolicy, SkillsCatalog = _skillsCatalog,
            Skills = _skills, Qualities = _qualities, MagicResonance = _magic,
            QualityPrerequisiteDigest = _qualityPrerequisiteDigest, ContextualQualities = _contextualQualities,
            Resources = _resources, Gear = _gear, Lifestyles = _lifestyles,
            Reputation = _reputation, LifeModules = _lifeModules.CapturedState
        });
        if (_karmaGrantSources is not null)
            Digest = CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(new
            {
                Semantics = "chummer.workspace-continuation-karma-grant-source-capture/v1",
                BaseCaptureDigest = Digest, KarmaGrantSources = _karmaGrantSources
            });
        if (pendingPurchases)
            Digest = CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(new
            {
                Semantics = "chummer.workspace-continuation-purchase-source-capture/v1",
                BaseCaptureDigest = Digest, ContactsPolicy = _contactsPolicy, CarryoverPolicy = _carryoverPolicy,
                LifestyleBasisDigest = _lifestyleBasisXml is null ? null
                    : CharacterCreationFoundationDraftLedgerIntegrity.ComputeRawCharacterXmlDigest(_lifestyleBasisXml),
                PendingLifestyles = _pendingLifestyles
            });
        if (includeCompletionInputs)
            Digest = CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(new
            {
                Semantics = "chummer.workspace-continuation-completion-source-capture/v1",
                BaseCaptureDigest = Digest, EffectivePolicy = _effectivePolicy,
                PrioritySkillKarmaPolicy = _prioritySkillKarmaPolicy, Loadout = _loadout, LoadoutLegality = _loadoutLegality,
                ContactsPolicy = _contactsPolicy, CarryoverPolicy = _carryoverPolicy
            });
    }

    public string Digest { get; }
    public ILifeModulesCatalogService LifeModules => _lifeModules;
    public bool LifeModulesResolved => _lifeModules.CapturedState.Resolved;

    public static bool TryCapture(ICharacterSourceDataContext source, string characterXml,
        ILifeModulesCatalogService lifeModules,
        [NotNullWhen(true)] out WorkspaceContinuationSourceCapture? capture,
        CharacterCreationPrerequisiteDraft? qualityPrerequisite = null,
        WorkspaceStoredDocument? workspace = null, ICharacterSourceDataResolver? resolver = null,
        bool includeCompletionInputs = false)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(characterXml);
        ArgumentNullException.ThrowIfNull(lifeModules);
        capture = null;
        try
        {
            if (workspace is not null && !string.Equals(workspace.Document.Content, characterXml, StringComparison.Ordinal))
                return false;
            capture = new(source, characterXml, lifeModules, qualityPrerequisite, workspace, resolver, includeCompletionInputs);
            return true;
        }
        catch (Exception exception) when (IsSourceFailure(exception))
        {
            return false;
        }
    }

    public ICharacterSourceDataResolver CreateResolver() => new FrozenResolver(this);

    private delegate bool SourceReader<T>(out T value);

    private static Captured<T> Capture<T>(SourceReader<T> read, T unavailable) where T : class
    {
        T value;
        bool resolved;
        try
        {
            resolved = read(out value);
        }
        catch (Exception exception) when (IsSourceFailure(exception))
        {
            return new(false, unavailable);
        }
        if (resolved && value is null)
            throw new InvalidDataException("Resolved continuation source is missing.");
        return new(resolved, value ?? unavailable);
    }

    private static bool IsSourceFailure(Exception exception) => exception is ArgumentException
        or FormatException or IOException or InvalidOperationException or UnauthorizedAccessException
        or System.Xml.XmlException or JsonException or NotSupportedException or OverflowException;

    // Serialize at capture and deserialize at each read. Copying only the outer
    // records would leave arrays/dictionaries shared with sources and consumers.
    private sealed class Captured<T> where T : class
    {
        public Captured(bool resolved, T value)
        {
            Resolved = resolved;
            Value = JsonSerializer.SerializeToElement(value);
            _ = Copy(); // Refuse a capture that its frozen reader cannot materialize.
        }

        public bool Resolved { get; }
        public JsonElement Value { get; }
        public T Copy() => Value.Deserialize<T>()
            ?? throw new InvalidDataException("Captured continuation source is missing.");
        public bool Read(out T value)
        {
            value = Copy();
            return Resolved;
        }
    }

    private sealed record ReputationSource(CharacterCareerReputationSettings Settings, string RawRuleState);
    private sealed record AttributePolicySource(CharacterCreationAttributePolicy? Policy);
    private sealed record KarmaTalentsSource(CharacterCreationKarmaTalentCatalog? Catalog);
    private sealed record KarmaSkillsPolicySource(CharacterCreationKarmaSkillsPolicy? Policy);
    private sealed record KarmaGrantSources(string MetatypeOptionId, string TalentOptionId,
        IReadOnlyList<CharacterCreationTalentQualitySource> MetatypeQualities,
        CharacterCreationTalentQualitySource? TalentQuality);
    private sealed record EffectivePolicySource(CharacterCreationEffectivePolicyContext? Policy);
    private sealed record LoadoutLegalitySource(CharacterCreationLoadoutLegalityPolicy? Policy);
    private sealed record SkillsCatalogSource(CharacterCreationSkillsCatalog? Catalog);
    private sealed record ContactsPolicySource(CharacterCreationKarmaContactsPolicy? Policy);
    private sealed record CarryoverPolicySource(CharacterCreationKarmaCarryoverPolicy? Policy);

    private sealed class FrozenResolver(WorkspaceContinuationSourceCapture capture) : ICharacterSourceDataResolver
    {
        public ICharacterSourceDataContext? TryCreateContext(string characterXml) =>
            string.Equals(characterXml, capture._characterXml, StringComparison.Ordinal)
                ? new FrozenContext(capture)
                : capture._lifestyleBasisXml is not null
                    && string.Equals(characterXml, capture._lifestyleBasisXml, StringComparison.Ordinal)
                    ? new FrozenLifestyleContext(capture) : null;
    }

    private sealed class FrozenLifestyleContext(WorkspaceContinuationSourceCapture capture) : ICharacterSourceDataContext
    {
        public bool TryResolveCreationLifestylesAuthority(out CharacterCreationLifestylesAuthority authority)
            => capture._pendingLifestyles.Read(out authority);
        public bool TryResolveCyberwareGradeDeviceRating(string gradeName, string improvementSource, out int deviceRating)
        { deviceRating = 0; return false; }
        public bool TryResolveVehicleModBonuses(string sourceId, string name, out CharacterVehicleModSourceBonuses bonuses)
        { bonuses = CharacterVehicleModSourceBonuses.Empty; return false; }
    }

    private sealed class FrozenContext(WorkspaceContinuationSourceCapture capture) : ICharacterSourceDataContext
    {
        public bool TryResolveCreationEffectivePolicy(out CharacterCreationEffectivePolicyContext? policy)
        {
            bool resolved = capture._effectivePolicy.Read(out var source);
            policy = source.Policy;
            return resolved;
        }
        public bool TryResolveCreationPrioritySkillKarmaPolicy(out CharacterCreationKarmaSkillsPolicy? policy)
        {
            bool resolved = capture._prioritySkillKarmaPolicy.Read(out var source);
            policy = source.Policy;
            return resolved;
        }
        public bool TryResolveCreationLoadoutLegalityPolicy(out CharacterCreationLoadoutLegalityPolicy? policy)
        {
            bool resolved = capture._loadoutLegality.Read(out var source);
            policy = source.Policy;
            return resolved;
        }
        public bool TryResolveCreationLoadoutAuthority(out CharacterCreationLoadoutAuthority authority)
            => capture._loadout.Read(out authority);
        public bool TryResolveCreationSourceProfile(out CharacterCreationSourceProfileAuthority authority) => capture._profile.Read(out authority);
        public bool TryResolveCreationAttributePolicy(out CharacterCreationAttributePolicy? policy)
        {
            bool resolved = capture._attributePolicy.Read(out var source);
            policy = source.Policy;
            return resolved;
        }
        public bool TryResolveCreationMetatypeCatalog(out CharacterCreationMetatypeCatalogAuthority authority) => capture._metatypes.Read(out authority);
        public bool TryResolveCreationKarmaTalents(out CharacterCreationKarmaTalentCatalog? catalog)
        {
            bool resolved = capture._karmaTalents.Read(out var source);
            catalog = source.Catalog;
            return resolved;
        }
        public bool TryResolveCreationKarmaSkillsPolicy(out CharacterCreationKarmaSkillsPolicy? policy)
        {
            bool resolved = capture._karmaSkillsPolicy.Read(out var source);
            policy = source.Policy;
            return resolved;
        }
        public bool TryResolveCreationKarmaGrantSources(string metatypeOptionId, string talentOptionId,
            out IReadOnlyList<CharacterCreationTalentQualitySource> metatypeQualities,
            out CharacterCreationTalentQualitySource? talentQuality)
        {
            metatypeQualities = [];
            talentQuality = null;
            if (capture._karmaGrantSources is null
                || !capture._karmaGrantSources.Read(out var source)
                || !string.Equals(source.MetatypeOptionId, metatypeOptionId, StringComparison.Ordinal)
                || !string.Equals(source.TalentOptionId, talentOptionId, StringComparison.Ordinal))
                return false;
            metatypeQualities = source.MetatypeQualities;
            talentQuality = source.TalentQuality;
            return true;
        }
        public bool TryResolveCreationSkillsCatalog(out CharacterCreationSkillsCatalog? catalog)
        {
            bool resolved = capture._skillsCatalog.Read(out var source);
            catalog = source.Catalog;
            return resolved;
        }
        public bool TryResolveCreationPrerequisiteAuthority(out CharacterCreationPrerequisiteAuthority authority) => capture._prerequisite.Read(out authority);
        public bool TryResolveCreationSkillsAuthority(out CharacterCreationSkillsAuthority authority) => capture._skills.Read(out authority);
        public bool TryResolveCreationQualitiesAuthority(out CharacterCreationQualitiesAuthority authority) => capture._qualities.Read(out authority);
        public bool TryResolveCreationQualitiesAuthority(CharacterCreationPrerequisiteDraft prerequisite,
            out CharacterCreationQualitiesAuthority authority)
        {
            authority = CharacterCreationQualitiesAuthority.Unavailable;
            if (prerequisite is null || capture._qualityPrerequisiteDigest is null
                || !string.Equals(capture._qualityPrerequisiteDigest,
                    CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(prerequisite),
                    StringComparison.Ordinal))
                return false;
            return capture._contextualQualities.Read(out authority);
        }
        public bool TryResolveCreationMagicResonanceAuthority(out CharacterCreationMagicResonanceAuthority authority) => capture._magic.Read(out authority);
        public bool TryResolveCreationResourcesAuthority(out CharacterCreationResourcesAuthority authority) => capture._resources.Read(out authority);
        public bool TryResolveCreationGearAuthority(out CharacterCreationGearAuthority authority) => capture._gear.Read(out authority);
        public bool TryResolveCreationLifestylesAuthority(out CharacterCreationLifestylesAuthority authority) => capture._lifestyles.Read(out authority);
        public bool TryResolveCreationContactsPolicy(out CharacterCreationKarmaContactsPolicy? policy)
        {
            bool resolved = capture._contactsPolicy.Read(out var source);
            policy = source.Policy;
            return resolved;
        }
        public bool TryResolveCreationCarryoverPolicy(out CharacterCreationKarmaCarryoverPolicy? policy)
        {
            bool resolved = capture._carryoverPolicy.Read(out var source);
            policy = source.Policy;
            return resolved;
        }

        public bool TryResolveCareerReputationSettings(out CharacterCareerReputationSettings settings, out string rawRuleState)
        {
            bool resolved = capture._reputation.Read(out var value);
            settings = value.Settings;
            rawRuleState = value.RawRuleState;
            return resolved;
        }

        public bool TryIsBookEnabled(string sourceCode, out bool enabled)
        {
            bool resolved = capture._profile.Read(out var profile);
            if (!resolved || profile.EnabledSourcebooks is not { } books || string.IsNullOrWhiteSpace(sourceCode))
            {
                enabled = false;
                return false;
            }
            enabled = books.Contains(sourceCode, StringComparer.OrdinalIgnoreCase);
            return true;
        }

        public bool TryResolveCyberwareGradeDeviceRating(string gradeName, string improvementSource, out int deviceRating)
        {
            deviceRating = 0;
            return false;
        }

        public bool TryResolveVehicleModBonuses(string sourceId, string name, out CharacterVehicleModSourceBonuses bonuses)
        {
            bonuses = CharacterVehicleModSourceBonuses.Empty;
            return false;
        }
    }

    private sealed record LifeModuleStageCapture(string Stage, IReadOnlyList<LifeModuleSummaryDto> Modules,
        IReadOnlyList<LifeModuleLegalOptionDto> Options);

    private sealed record LifeModuleCapture(LifeModuleCatalogAuthorityDto Authority,
        IReadOnlyList<LifeModuleStageDto> Stages, IReadOnlyList<LifeModuleSummaryDto> Modules,
        IReadOnlyList<LifeModuleLegalOptionDto> Options, IReadOnlyList<LifeModuleStageCapture> StageCaptures,
        IReadOnlyList<string> EnabledSources);

    private sealed class FrozenLifeModulesCatalog(Captured<LifeModuleCapture> state) : ILifeModulesCatalogService
    {
        public Captured<LifeModuleCapture> CapturedState => state;

        public static FrozenLifeModulesCatalog Capture(ILifeModulesCatalogService catalog,
            bool profileResolved, IReadOnlyList<string> enabledSources)
        {
            var unavailable = new LifeModuleCapture(new(string.Empty, string.Empty, []), [], [], [], [], []);
            if (!profileResolved)
                return new(new(false, unavailable));
            try
            {
                string[] sources = NormalizeSources(enabledSources);
                LifeModuleCatalogAuthorityDto authority = catalog.GetAuthority();
                LifeModuleStageDto[] stages = catalog.GetStages().ToArray();
                LifeModuleSummaryDto[] modules = catalog.GetModules().ToArray();
                LifeModuleLegalOptionDto[] options = catalog.GetOptionProjections(null, sources).ToArray();
                string[] stageNames = stages.Select(stage => stage.Name)
                    .Concat(modules.Select(module => module.Stage))
                    .Concat(options.Select(option => option.StageId))
                    .Append("Nationality")
                    .Distinct(StringComparer.Ordinal).OrderBy(name => name, StringComparer.Ordinal).ToArray();
                if (stageNames.Any(string.IsNullOrWhiteSpace)
                    || !CharacterCreationFoundationDraftLedgerIntegrity.IsCanonicalDigest(authority.RawXmlDigest))
                    return new(new(false, unavailable));
                LifeModuleStageCapture[] capturedStages = stageNames.Select(stage => new LifeModuleStageCapture(
                    stage, catalog.GetModules(stage).ToArray(),
                    catalog.GetOptionProjections(stage, sources).ToArray())).ToArray();
                return new(new(true, new(authority, stages, modules, options, capturedStages, sources)));
            }
            catch (Exception exception) when (IsSourceFailure(exception))
            {
                return new(new(false, unavailable));
            }
        }

        public LifeModuleCatalogAuthorityDto GetAuthority() => Read().Authority;
        public IReadOnlyList<LifeModuleStageDto> GetStages() => Read().Stages;

        public IReadOnlyList<LifeModuleSummaryDto> GetModules(string? stage = null)
        {
            LifeModuleCapture value = Read();
            return stage is null ? value.Modules : RequireStage(value, stage).Modules;
        }

        public IReadOnlyList<LifeModuleLegalOptionDto> GetOptionProjections(string? stage = null,
            IReadOnlyCollection<string>? enabledSources = null)
        {
            LifeModuleCapture value = Read();
            if (enabledSources is null || !NormalizeSources(enabledSources).SequenceEqual(
                    value.EnabledSources, StringComparer.OrdinalIgnoreCase))
                throw new InvalidOperationException("Life Module sources are outside the continuation capture.");
            return stage is null ? value.Options : RequireStage(value, stage).Options;
        }

        private LifeModuleCapture Read() => state.Resolved ? state.Copy()
            : throw new InvalidOperationException("Life Module continuation sources are unavailable.");

        private static LifeModuleStageCapture RequireStage(LifeModuleCapture value, string stage) =>
            value.StageCaptures.SingleOrDefault(item => string.Equals(item.Stage, stage, StringComparison.Ordinal))
            ?? throw new InvalidOperationException("Life Module stage is outside the continuation capture.");

        private static string[] NormalizeSources(IEnumerable<string> sources) => sources
            .Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(value => value, StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
