using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;

namespace Chummer.Application.Characters;

/// <summary>
/// Deterministically composes the projectable SR5 Priority draft graph.  It is
/// intentionally conservative: source nodes whose complete legacy bonus/effect
/// payload is not present in the typed draft fail closed rather than producing a
/// superficially valid but mechanically incomplete Chummer5 document.
/// </summary>
public static class CharacterCreationFinalizationProjector
{
    // Historical receipt replay has only the original sparse draft. Live ordinary
    // finalization supplies its validated skill state through the overload below.
    public static bool TryProject(
        WorkspaceStoredDocument workspace,
        out string characterXml,
        out CharacterCreationFinalizationDelta[] deltas,
        out string[] sourceAnchorIds,
        out decimal karmaRemaining,
        out decimal startingNuyen,
        out decimal nuyenRemaining,
        out string[] blockers,
        CharacterCreationKarmaCarryoverPolicy? carryoverPolicy,
        CharacterCreationFinalizationStartingCash? startingCash = null)
        => TryProject(workspace, out characterXml, out deltas, out sourceAnchorIds,
            out karmaRemaining, out startingNuyen, out nuyenRemaining, out blockers,
            carryoverPolicy, startingCash, skillsState: null);

    internal static bool TryProject(
        WorkspaceStoredDocument workspace,
        out string characterXml,
        out CharacterCreationFinalizationDelta[] deltas,
        out string[] sourceAnchorIds,
        out decimal karmaRemaining,
        out decimal startingNuyen,
        out decimal nuyenRemaining,
        out string[] blockers,
        CharacterCreationKarmaCarryoverPolicy? carryoverPolicy,
        CharacterCreationFinalizationStartingCash? startingCash,
        CharacterCreationSkillsState? skillsState)
        => TryProjectCore(workspace, out characterXml, out deltas, out sourceAnchorIds,
            out karmaRemaining, out startingNuyen, out nuyenRemaining, out blockers,
            carryoverPolicy, startingCash, contactsInputOnly: false, skillsState: skillsState);

    /// <summary>Read-only draft projection; does not choose starting cash or finalize the runner.</summary>
    internal static bool TryProjectContactInputs(WorkspaceStoredDocument workspace,
        CharacterCreationKarmaCarryoverPolicy carryoverPolicy, out string characterXml, out string[] blockers)
        => TryProjectCore(workspace, out characterXml, out _, out _, out _, out _, out _, out blockers,
            carryoverPolicy, null, contactsInputOnly: true, skillsState: null);

    /// <summary>Read-only augmentation inputs before the first Gear purchase. No draft or receipt is created.</summary>
    internal static bool TryProjectAugmentationInputs(WorkspaceStoredDocument workspace,
        CharacterCreationKarmaCarryoverPolicy carryoverPolicy, out string characterXml, out string[] blockers)
        => TryProjectCore(workspace, out characterXml, out _, out _, out _, out _, out _, out blockers,
            carryoverPolicy, null, contactsInputOnly: true, skillsState: null, augmentationInputOnly: true);

    private static bool TryProjectCore(
        WorkspaceStoredDocument workspace,
        out string characterXml,
        out CharacterCreationFinalizationDelta[] deltas,
        out string[] sourceAnchorIds,
        out decimal karmaRemaining,
        out decimal startingNuyen,
        out decimal nuyenRemaining,
        out string[] blockers,
        CharacterCreationKarmaCarryoverPolicy? carryoverPolicy,
        CharacterCreationFinalizationStartingCash? startingCash,
        bool contactsInputOnly,
        CharacterCreationSkillsState? skillsState,
        bool augmentationInputOnly = false)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        characterXml = string.Empty;
        deltas = [];
        sourceAnchorIds = [];
        karmaRemaining = 0;
        startingNuyen = 0;
        nuyenRemaining = 0;
        var failures = new List<string>();
        WorkspaceDocumentAuxiliaryState auxiliary = workspace.Document.AuxiliaryState;
        CharacterCreationLoadoutDraft? loadout = contactsInputOnly ? null : auxiliary.CharacterCreationLoadoutDraft;
        CharacterCreationPrerequisiteDraft? prerequisite = auxiliary.CharacterCreationPrerequisiteDraft;
        CharacterCreationAttributesDraft? attributes = auxiliary.CharacterCreationAttributesDraft;
        CharacterCreationSkillsDraft? skills = auxiliary.CharacterCreationSkillsDraft;
        CharacterCreationMagicResonanceDraft? magic = auxiliary.CharacterCreationMagicResonanceDraft;
        CharacterCreationQualitiesDraft? qualities = auxiliary.CharacterCreationQualitiesDraft;
        CharacterCreationResourcesDraft? resources = auxiliary.CharacterCreationResourcesDraft;
        CharacterCreationGearDraft? gear = auxiliary.CharacterCreationGearDraft;

        // Foundation is a Life Modules rules draft, not Priority/Sum-to-Ten biography.
        // It cannot arise through normal priority-table confirmation, but a stale or
        // foreign auxiliary draft must never be silently cleared by this
        // whole-build transaction, nor interpreted as extra Priority bonuses.
        if (auxiliary.CharacterCreationFoundationDraft is not null)
            failures.Add(CharacterCreationFinalizationBlockers.FoundationDraftNotApplicable);
        // Accepted Life Module decisions are durable provenance even when their
        // Foundation draft is absent; priority-table finalization cannot clear them.
        if (auxiliary.LifeModuleDecisionAcceptances is not null)
            failures.Add(
                CharacterCreationFinalizationBlockers.LifeModuleDecisionHistoryNotApplicable);

        if (prerequisite is null)
            failures.Add(CharacterCreationFinalizationBlockers.PrerequisiteDraftRequired);
        if (attributes is null)
            failures.Add(CharacterCreationFinalizationBlockers.AttributesDraftRequired);
        if (skills is null)
            failures.Add(CharacterCreationFinalizationBlockers.SkillsDraftRequired);
        bool magicRequired = !IsMundaneTalent(prerequisite);
        if (magic is null && magicRequired)
            failures.Add(CharacterCreationFinalizationBlockers.MagicResonanceDraftRequired);
        if (qualities is null)
            failures.Add(CharacterCreationFinalizationBlockers.QualitiesDraftRequired);
        if (resources is null)
            failures.Add(CharacterCreationFinalizationBlockers.ResourcesDraftRequired);
        if (gear is null && !augmentationInputOnly)
            failures.Add(CharacterCreationFinalizationBlockers.GearDraftRequired);
        if (gear is null && augmentationInputOnly
            && !CharacterCreationGearReceiptLedgerIntegrity.IsValidLedger(workspace.Id, workspace.ContentRevision,
                null, auxiliary.CharacterCreationGearReceipts))
            failures.Add(CharacterCreationFinalizationBlockers.DraftAuthorityInvalid);
        if (failures.Count != 0)
        {
            blockers = Normalize(failures);
            return false;
        }

        if (!contactsInputOnly && !HasValidSavedLoadout(workspace))
        {
            blockers = [CharacterCreationFinalizationBlockers.DraftAuthorityInvalid];
            return false;
        }

        if (prerequisite!.BuildMethod is not (CharacterCreationBuildMethods.Priority
                or CharacterCreationBuildMethods.SumToTen))
            failures.Add(CharacterCreationFinalizationBlockers.BuildMethodNotReady);
        if (prerequisite.HeritageSelection is null || prerequisite.TalentSelection is null)
            failures.Add(CharacterCreationFinalizationBlockers.DraftAuthorityInvalid);

        if (!CharacterCreationAwakenedLegacyProjector.TryResolvePowerPointPurchase(magic, attributes!, out var powerPointPurchase))
            failures.Add(CharacterCreationFinalizationBlockers.DraftAuthorityInvalid);
        if (!CharacterCreationPriorityKarmaBudget.TryEvaluate(
                qualities!.KarmaRemaining, resources!.KarmaInvestment, powerPointPurchase, out int remaining))
            failures.Add(CharacterCreationFinalizationBlockers.GlobalKarmaExceeded);
        karmaRemaining = remaining;
        startingNuyen = resources.FinalizationContribution.StartingNuyen;
        nuyenRemaining = (gear?.Budget.RemainingNuyen ?? startingNuyen) - (loadout?.PurchaseCost ?? 0m)
            - (contactsInputOnly ? 0m : auxiliary.CharacterCreationAugmentationDraft?.PurchaseCost ?? 0m);
        if (nuyenRemaining < 0)
            failures.Add(CharacterCreationResourcesBlockers.InsufficientNuyen);
        CharacterCreationBootstrapBinding? bootstrap = auxiliary.CharacterCreationBootstrapBinding;
        if (!CharacterCreationKarmaFinalizationBudgetRules.IsValidPolicy(carryoverPolicy)
            || bootstrap is null || carryoverPolicy!.SettingsProfileId != bootstrap.SettingsProfileId
            || carryoverPolicy.RawProfileInputsDigest != bootstrap.RawProfileInputsDigest
            || carryoverPolicy.MaximumNuyen != resources.Budget.CarryoverLimit)
            failures.Add(CharacterCreationFinalizationBlockers.CarryoverPolicyUnavailable);
        if (failures.Count != 0)
        {
            blockers = Normalize(failures);
            return false;
        }

        decimal karmaBeforeCarryover = karmaRemaining;
        decimal nuyenBeforeCarryover = nuyenRemaining;
        karmaRemaining = Math.Min(karmaBeforeCarryover, carryoverPolicy!.MaximumKarma);
        nuyenRemaining = Math.Min(nuyenBeforeCarryover, carryoverPolicy.MaximumNuyen);

        try
        {
            XDocument document = XDocument.Parse(workspace.Document.Content, LoadOptions.PreserveWhitespace);
            XElement root = document.Root
                ?? throw new InvalidDataException("Character root is missing.");
            if (root.Name != "character"
                || ReadDirect(root, "created") is not string createdText
                || !bool.TryParse(createdText, out bool created)
                || created)
            {
                throw new InvalidDataException("Character is not an uncreated Chummer document.");
            }
            EnsureEmptyOwnedContainer(root, "qualities");
            EnsureEmptyOwnedContainer(root, "gears");
            if (!contactsInputOnly || augmentationInputOnly)
            {
                // Imported or unpriced XML is never a substitute for a saved
                // purchase, even when there is no manual draft to project.
                foreach (string name in augmentationInputOnly
                    ? new[] { "gears", "weapons", "armors" } : new[] { "weapons", "armors" })
                {
                    XElement[] containers = root.Elements(name).ToArray();
                    if (containers.Length > 1 || containers.Any(node => node.HasElements
                            || node.HasAttributes || !string.IsNullOrWhiteSpace(node.Value)))
                    {
                        blockers = [CharacterCreationLoadoutCompletionSchemas.ExistingGraphUnsupported];
                        return false;
                    }
                }
            }

            CharacterCreationPriorityHeritageSelection heritage = prerequisite.HeritageSelection!;
            var projected = new List<CharacterCreationFinalizationDelta>();
            int order = 0;
            foreach (string field in CharacterCreationCareerBaseline.InitializeMissing(root))
                AddDelta(projected, ref order, $"career-initialization:{field}",
                    CharacterCreationFinalizationDeltaKinds.Lifecycle, field, null,
                    ReadDirect(root, field), 0, 0, []);
            AddDelta(projected, ref order, "lifecycle:created",
                CharacterCreationFinalizationDeltaKinds.Lifecycle, "created", "False", "True", 0, 0,
                prerequisite.SourceAnchorIds);
            AddDelta(projected, ref order, "metatype:selected",
                CharacterCreationFinalizationDeltaKinds.Metatype, heritage.MetatypeSourceId,
                ReadDirect(root, "metatype"), heritage.MetatypeName, heritage.KarmaCost, 0,
                heritage.SourceAnchorIds, heritage.MetatypeName);

            CharacterCreationHeritageGraph832.ApplyIdentity(root, heritage);
            SetDirect(root, "metatypebp", heritage.KarmaCost.ToString(CultureInfo.InvariantCulture));
            SetDirect(root, "buildmethod", prerequisite.BuildMethod);
            foreach (CharacterCreationPriorityAssignment assignment in prerequisite.Assignments
                         .OrderBy(static assignment => assignment.Order))
            {
                string legacyElement = assignment.CategoryId switch
                {
                    CharacterCreationPriorityCategoryIds.Heritage => "prioritymetatype",
                    CharacterCreationPriorityCategoryIds.Talent => "priorityspecial",
                    CharacterCreationPriorityCategoryIds.Attributes => "priorityattributes",
                    CharacterCreationPriorityCategoryIds.Skills => "priorityskills",
                    CharacterCreationPriorityCategoryIds.Resources => "priorityresources",
                    _ => throw new InvalidDataException("Unknown Priority category.")
                };
                string value = string.Create(CultureInfo.InvariantCulture,
                    $"{assignment.Rank},{assignment.SumToTenValue}");
                SetDirect(root, legacyElement, value);
                AddDelta(projected, ref order, $"priority:{assignment.CategoryId}",
                    CharacterCreationFinalizationDeltaKinds.Build, assignment.CategoryId,
                    null, value, 0, 0, assignment.SourceAnchorIds);
            }
            SetDirect(root, "prioritytalent", prerequisite.TalentSelection!.Value);
            SetDirect(root, "sumtoten", prerequisite.SumToTenTarget.GetValueOrDefault()
                .ToString(CultureInfo.InvariantCulture));

            if (!CharacterCreationMetatypeBaseBonusMaterializer.TryApply(heritage, root, projected, ref order,
                    (element, name) => GetOrCreateDirectContainer(element, name)))
            {
                blockers = [CharacterCreationFinalizationBlockers.AwakenedEffectsNotProjectable];
                return false;
            }
            CharacterCreationHeritageGraph832.ApplyMovement(root, heritage);
            ReplaceDirect(root, BuildAttributes(attributes!, projected, ref order));
            IReadOnlyList<CharacterCreationSkillProjection> finalSkills = skills!.Skills;
            if (!contactsInputOnly && skillsState is not null
                && !CharacterCreationSkillsService.TryProjectFinalizationSkills(
                    workspace, skillsState, out finalSkills))
            {
                blockers = [CharacterCreationFinalizationBlockers.DraftAuthorityInvalid];
                return false;
            }
            ReplaceDirect(root, BuildSkills(finalSkills, skills.SkillGroups, skills.ActivePointTotal,
                skills.SkillGroupPointTotal, skills.DraftDigest, projected, ref order));
            SetDirect(root, "magenabled", "False");
            SetDirect(root, "resenabled", "False");
            SetDirect(root, "depenabled", "False");
            SetDirect(root, "adept", "False");
            SetDirect(root, "magician", "False");
            SetDirect(root, "technomancer", "False");
            SetDirect(root, "ai", "False");
            BuildQualityAndEffectGraph(
                root,
                qualities,
                attributes!,
                projected,
                ref order);
            if (!CharacterCreationPriorityRacialQualities.TryApply(root, heritage, prerequisite.DraftDigest,
                    projected, ref order))
            {
                blockers = [CharacterCreationFinalizationBlockers.AwakenedEffectsNotProjectable];
                return false;
            }
            if (gear is not null)
            {
                if (gear.Lines.Any(line => line.Focus is not null))
                    throw new InvalidDataException("Typed focus selections require the whole completion graph compiler.");
                ReplaceDirect(root, BuildGearGraph(gear, projected, ref order));
            }
            if (loadout is not null)
            {
                if (!CharacterCreationLoadoutSourceProjector.TryBuildGraph(loadout.Lines, loadout.DraftDigest,
                        out var weapons, out var armor, loadout.Instances))
                {
                    blockers = [CharacterCreationFinalizationBlockers.DraftAuthorityInvalid];
                    return false;
                }
                ReplaceDirect(root, new XElement("weapons", weapons));
                ReplaceDirect(root, new XElement("armors", armor));
                foreach (var line in loadout.Lines.OrderBy(row => row.OptionId, StringComparer.Ordinal))
                    AddDelta(projected, ref order, $"loadout:{line.OptionId}", line.Kind, line.OptionId,
                        null, line.Quantity.ToString(CultureInfo.InvariantCulture), 0, line.TotalCost,
                        line.SourceAnchorIds, line.Name);
            }
            if (!CharacterCreationAwakenedLegacyProjector.TryApply(root, prerequisite, attributes!, skills!, magic,
                    projected, ref order))
            {
                blockers = [CharacterCreationFinalizationBlockers.AwakenedEffectsNotProjectable];
                return false;
            }
            CharacterCareerReputationProjector.ValidateSavedInputShape(root);
            EnsureEmptyOwnedContainer(root, "lifestyles");
            if (contactsInputOnly)
            {
                // Internal calculation input only. Keep the uncreated lifecycle
                // and do not invent a cash roll or issue a finalization plan.
                SetDirect(root, "karma", karmaBeforeCarryover.ToString(CultureInfo.InvariantCulture));
                characterXml = document.ToString(SaveOptions.DisableFormatting);
                blockers = [];
                return true;
            }
            if (!CharacterCreationAugmentationRules.TryApply(workspace, document.ToString(SaveOptions.DisableFormatting), out string augmentedXml))
            {
                blockers = [CharacterCreationFinalizationBlockers.DraftAuthorityInvalid];
                return false;
            }
            document = XDocument.Parse(augmentedXml);
            root = document.Root!;
            foreach (var line in auxiliary.CharacterCreationAugmentationDraft?.Lines ?? [])
                AddDelta(projected, ref order, $"augmentation:{line.InstanceId:D}", "augmentation", line.InstanceId.ToString("D"),
                    null, $"{line.Name} / {line.Quote.GradeName} / rating {line.Selection.Rating}; Essence {line.Quote.PreviousEssence} to {line.Quote.NewEssence}",
                    0, line.Quote.ChargedCost, [line.Selection.SourceId.ToString("D")], line.Name);
            foreach (var effect in auxiliary.CharacterCreationAugmentationDraft?.SpecialAttributeEffects ?? [])
                AddDelta(projected, ref order, $"augmentation-effect:{effect.ImprovedName}", "attribute", effect.ImprovedName,
                    null, $"Create minimum {effect.Minimum}, maximum {effect.Maximum}", 0, 0, [], effect.ImprovedName);
            if (auxiliary.CharacterCreationContactsDraft is { } contactsDraft)
            {
                if (!CharacterCreationContactsDraftRules.IsValidShape(workspace.Id, workspace.ContentRevision, contactsDraft)
                    || !CharacterCreationContactsDraftRules.TryProject(workspace, contactsDraft, out var contactProjection)
                    || contactProjection is null
                    || CharacterCreationContactsDraftRules.ValidatePointOnlySelection(contactProjection).Length != 0)
                {
                    blockers = [CharacterCreationFinalizationBlockers.DraftAuthorityInvalid];
                    return false;
                }
                EnsureEmptyOwnedContainer(root, "contacts");
                XElement contactRoot = XDocument.Parse(contactProjection.Content).Root!;
                ReplaceDirect(root, new XElement(contactRoot.Element("contacts")!));
                SetDirect(root, "contactpoints", contactRoot.Element("contactpoints")!.Value);
                foreach (var contact in contactsDraft.Contacts)
                    AddDelta(projected, ref order, $"contact:{contact.ContactId:D}",
                        "contact", contact.ContactId.ToString("D"), null, contact.Identity.Name, 0, 0,
                        contactsDraft.Policy.SourceAnchorIds, contact.Identity.Name);
            }
            XElement? purchasedLifestyles = null;
            var lifestyleDraft = auxiliary.CharacterCreationLifestylesDraft;
            if (lifestyleDraft is not null)
            {
                if (!CharacterCreationLifestylesDraftRules.IsValidShape(workspace.Id, workspace.ContentRevision, lifestyleDraft)
                    || !CharacterCreationLifestylesDraftRules.TryProject(workspace, lifestyleDraft,
                        out var lifestyleProjection, out var lifestyleRows, out var lifestyleBudget)
                    || lifestyleProjection is null || lifestyleBudget is not { IsExact: true, Overspend: 0 })
                {
                    blockers = [CharacterCreationFinalizationBlockers.DraftAuthorityInvalid];
                    return false;
                }
                purchasedLifestyles = new XElement(XDocument.Parse(lifestyleProjection.Content).Root!.Element("lifestyles")!);
                // The lifestyle budget already includes Gear and the saved
                // manual loadout. Do not subtract either purchase again.
                nuyenBeforeCarryover = lifestyleBudget.Remaining;
                nuyenRemaining = Math.Min(nuyenBeforeCarryover, carryoverPolicy.MaximumNuyen);
                foreach (var row in lifestyleRows)
                    AddDelta(projected, ref order, $"lifestyle:{row.Configuration.LifestyleId:D}",
                        "lifestyle", row.Configuration.LifestyleId.ToString("D"), null,
                        row.Configuration.Increments.ToString(CultureInfo.InvariantCulture), 0, row.Economics.TotalCost,
                        row.SourceAnchorIds, row.Configuration.Name);
            }
            // Readiness validates all non-cash inputs without fabricating a roll.
            // A real projection/confirmation always requires the explicit choice.
            if (startingCash is null)
            {
                blockers = [CharacterCreationFinalizationBlockers.StartingCashChoiceRequired];
                return false;
            }
            if (!CharacterCreationFinalizationStartingCashRules.IsValid(startingCash)
                || !CharacterCreationFinalizationStartingCashRules.MatchesPurchases(startingCash, lifestyleDraft)
                || startingCash.Source.SettingsProfileId != carryoverPolicy.SettingsProfileId
                || startingCash.Source.RawProfileInputsDigest != carryoverPolicy.RawProfileInputsDigest)
            {
                blockers = [CharacterCreationFinalizationBlockers.StartingCashChoiceInvalid];
                return false;
            }
            decimal cash;
            if (lifestyleDraft is { Lifestyles.Count: > 0 })
            {
                cash = checked(startingCash.Choice.DiceTotal * startingCash.Source.Multiplier);
                ReplaceDirect(root, purchasedLifestyles!);
            }
            else
            {
                if (!CharacterCreationFinalizationStartingCashRules.TryProject(workspace.Id, startingCash,
                        out cash, out var defaultLifestyle))
                {
                    blockers = [CharacterCreationFinalizationBlockers.StartingCashChoiceInvalid];
                    return false;
                }
                ReplaceDirect(root, new XElement("lifestyles", defaultLifestyle!));
            }
            decimal carriedNuyen = nuyenRemaining;
            startingNuyen = cash;
            nuyenRemaining = checked(carriedNuyen + cash);
            SetDirect(root, "karma", karmaRemaining.ToString(CultureInfo.InvariantCulture));
            SetDirect(root, "nuyen", nuyenRemaining.ToString(CultureInfo.InvariantCulture));
            // Legacy startingnuyen records creation funding, not lifestyle cash.
            // The latter is included only in the Career balance and this receipt.
            SetDirect(root, "startingnuyen", resources.FinalizationContribution.StartingNuyen.ToString(CultureInfo.InvariantCulture));
            SetDirect(root, "nuyenbp", resources.KarmaInvestment.ToString(CultureInfo.InvariantCulture));
            SetDirect(root, "created", "True");
            root.Elements(CharacterCreationBootstrapXml.MarkerElement).Remove();

            AddDelta(projected, ref order, "resources:starting-nuyen",
                CharacterCreationFinalizationDeltaKinds.Resources, "startingnuyen", null,
                resources.FinalizationContribution.StartingNuyen.ToString(CultureInfo.InvariantCulture),
                resources.KarmaInvestment, 0, resources.SourceAnchorIds);
            AddDelta(projected, ref order, "resources:remaining-nuyen",
                CharacterCreationFinalizationDeltaKinds.Resources, "nuyen", null,
                nuyenBeforeCarryover.ToString(CultureInfo.InvariantCulture),
                0, gear!.Budget.BasketCost, gear.FinalizationContribution.SourceAnchorIds);
            // Discarded creation budget is not a purchase. Expose both exact
            // reductions for review without charging expense deltas twice.
            AddDelta(projected, ref order, "carryover:karma",
                CharacterCreationFinalizationDeltaKinds.Resources, "karma",
                karmaBeforeCarryover.ToString(CultureInfo.InvariantCulture),
                karmaRemaining.ToString(CultureInfo.InvariantCulture), 0, 0,
                carryoverPolicy.SourceAnchorIds);
            AddDelta(projected, ref order, "carryover:nuyen",
                CharacterCreationFinalizationDeltaKinds.Resources, "nuyen",
                nuyenBeforeCarryover.ToString(CultureInfo.InvariantCulture),
                carriedNuyen.ToString(CultureInfo.InvariantCulture), 0, 0,
                carryoverPolicy.SourceAnchorIds);
            AddDelta(projected, ref order, "starting-cash:lifestyle",
                CharacterCreationFinalizationDeltaKinds.Resources, "lifestyle", null,
                startingCash.Source.Name, 0, 0, startingCash.Source.SourceAnchorIds);
            AddDelta(projected, ref order, "starting-cash:dice",
                CharacterCreationFinalizationDeltaKinds.Resources, "starting-cash-dice", null,
                startingCash.Choice.DiceTotal.ToString(CultureInfo.InvariantCulture), 0, 0,
                startingCash.Source.SourceAnchorIds);
            AddDelta(projected, ref order, "starting-cash:nuyen",
                CharacterCreationFinalizationDeltaKinds.Resources, "nuyen",
                carriedNuyen.ToString(CultureInfo.InvariantCulture),
                nuyenRemaining.ToString(CultureInfo.InvariantCulture), 0, 0,
                startingCash.Source.SourceAnchorIds);

            characterXml = document.ToString(SaveOptions.DisableFormatting);
            deltas = projected.OrderBy(static delta => delta.Order).ToArray();
            sourceAnchorIds = prerequisite.SourceAnchorIds
                .Concat(attributes!.SourceAnchorIds)
                .Concat(skills!.SourceAnchorIds)
                .Concat(magic?.SourceAnchorIds ?? [])
                .Concat(qualities.SourceAnchorIds)
                .Concat(resources.SourceAnchorIds)
                .Concat(gear.FinalizationContribution.SourceAnchorIds)
                .Concat(loadout?.Lines.SelectMany(line => line.SourceAnchorIds) ?? [])
                .Concat(lifestyleDraft is null ? [] : CharacterCreationLifestyleSourceAnchors.All)
                .Concat(carryoverPolicy.SourceAnchorIds)
                .Concat(startingCash.Source.SourceAnchorIds)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(static anchor => anchor, StringComparer.Ordinal)
                .ToArray();
            blockers = [];
            return true;
        }
        catch (Exception exception) when (exception is InvalidDataException
                                          or OverflowException
                                          or InvalidOperationException
                                          or XmlException)
        {
            blockers = [CharacterCreationFinalizationBlockers.DraftAuthorityInvalid];
            characterXml = string.Empty;
            deltas = [];
            sourceAnchorIds = [];
            return false;
        }
    }

    // This same proof is used by normal projection and durable transition
    // replay. Live source admission belongs to the finalization service; the
    // archive retains this exact graph and its selected source closure.
    private static bool HasValidSavedLoadout(WorkspaceStoredDocument workspace)
    {
        var state = workspace.Document.AuxiliaryState;
        var draft = state.CharacterCreationLoadoutDraft;
        if (!CharacterCreationLoadoutReceiptLedgerIntegrity.IsValidLedger(workspace.Id, workspace.ContentRevision,
                draft, state.CharacterCreationLoadoutReceipts)) return false;
        if (draft is null) return true;
        string rawDigest = ComputeRawCharacterXmlDigest(workspace.Document.Content);
        return state.CharacterCreationResourcesDraft is { } funding
            && state.CharacterCreationGearDraft is { } gear
            && state.CharacterCreationBootstrapBinding is { } bootstrap
            && draft.RawCharacterXmlDigest == rawDigest
            && draft.Authority.RulesetId == workspace.Document.RulesetId
            && draft.Authority.SettingsProfileId == bootstrap.SettingsProfileId
            && draft.Authority.ProfileDigest == bootstrap.RawProfileInputsDigest
            && CharacterCreationResourcesReceiptLedgerIntegrity.IsValidLedger(workspace.Id, workspace.ContentRevision,
                funding, state.CharacterCreationResourcesReceipts)
            && funding.BaseRawCharacterXmlDigest == rawDigest
            && CharacterCreationLoadoutReceiptLedgerIntegrity.HasFunding(draft, funding, state.CharacterCreationResourcesReceipts)
            && CharacterCreationGearReceiptLedgerIntegrity.IsValidLedger(workspace.Id, workspace.ContentRevision,
                gear, state.CharacterCreationGearReceipts)
            && gear.BaseRawCharacterXmlDigest == rawDigest
            && gear.ResourcesDraftRevision == funding.DraftRevision
            && gear.ResourcesDraftDigest == funding.DraftDigest
            && gear.Budget.TotalStartingNuyen == funding.Budget.TotalStartingNuyen;
    }

    public static string ComputeRawCharacterXmlDigest(string characterXml) =>
        "sha256:" + Convert.ToHexStringLower(
            SHA256.HashData(Encoding.UTF8.GetBytes(characterXml ?? string.Empty)));

    public static bool IsMundaneTalent(CharacterCreationPrerequisiteDraft? prerequisite) =>
        prerequisite?.TalentSelection is { } talent
        && string.Equals(talent.Value, CharacterCreationMagicResonanceKinds.Mundane,
            StringComparison.OrdinalIgnoreCase)
        && talent.Magic is null
        && talent.Resonance is null
        && talent.Depth is null;

    internal static XElement BuildAttributes(
        CharacterCreationAttributesDraft draft,
        ICollection<CharacterCreationFinalizationDelta> deltas,
        ref int order)
        => BuildAttributes(draft.Attributes, deltas, ref order);

    // These internal graph builders consume already evaluated Core rows. They
    // do not admit sources, invent saved drafts, or grant mutation authority.
    internal static XElement BuildAttributes(
        IReadOnlyList<CharacterCreationAttributeProjection> attributes,
        ICollection<CharacterCreationFinalizationDelta> deltas,
        ref int order)
    {
        var container = new XElement("attributes");
        foreach (CharacterCreationAttributeProjection attribute in attributes
                     .OrderBy(static item => AttributeOrder(item.AttributeId))
                     .ThenBy(static item => item.AttributeId, StringComparer.Ordinal))
        {
            int baseValue = Math.Max(0, attribute.PriorityPointsSpent);
            var node = new XElement("attribute",
                new XElement("name", attribute.AttributeId),
                new XElement("metatypemin", attribute.Minimum),
                new XElement("metatypemax", attribute.Maximum),
                new XElement("metatypeaugmax", attribute.AugmentedMaximum),
                new XElement("base", baseValue),
                new XElement("karma", Math.Max(0, attribute.KarmaLevels)),
                new XElement("metatypecategory", "Standard"),
                new XElement("totalvalue", attribute.Current));
            container.Add(node);
            AddDelta(deltas, ref order, $"attribute:{attribute.AttributeId}",
                CharacterCreationFinalizationDeltaKinds.Attribute, attribute.AttributeId,
                null, attribute.Current.ToString(CultureInfo.InvariantCulture),
                attribute.KarmaCost, 0, attribute.SourceAnchorIds);
        }
        return container;
    }

    internal static XElement BuildSkills(
        CharacterCreationSkillsDraft draft,
        ICollection<CharacterCreationFinalizationDelta> deltas,
        ref int order)
        => BuildSkills(draft.Skills, draft.SkillGroups, draft.ActivePointTotal,
            draft.SkillGroupPointTotal, draft.DraftDigest, deltas, ref order);

    internal static XElement BuildSkills(
        IReadOnlyList<CharacterCreationSkillProjection> skills,
        IReadOnlyList<CharacterCreationSkillGroupProjection> skillGroups,
        int activePointTotal,
        int skillGroupPointTotal,
        string instanceSeed,
        ICollection<CharacterCreationFinalizationDelta> deltas,
        ref int order)
    {
        var active = new XElement("skills");
        var knowledge = new XElement("knoskills");
        foreach (CharacterCreationSkillProjection skill in skills
                     .OrderBy(static item => item.Kind, StringComparer.Ordinal)
                     .ThenBy(static item => item.SourceSkillId, StringComparer.Ordinal))
        {
            XElement node = BuildSkill(skill, instanceSeed);
            (skill.Kind == CharacterCreationSkillKinds.Knowledge ? knowledge : active).Add(node);
            AddDelta(deltas, ref order, $"skill:{skill.Kind}:{skill.SourceSkillId}",
                CharacterCreationFinalizationDeltaKinds.Skill, skill.SourceSkillId,
                null, skill.IsNativeLanguage ? "native" : skill.EffectiveRating?.ToString(CultureInfo.InvariantCulture),
                skill.KarmaCost, 0, skill.SourceAnchorIds,
                skill.SpecializationName is { Length: > 0 } specialization
                    ? $"{skill.Name} ({specialization})" : skill.Name);
        }

        var groups = new XElement("groups");
        foreach (CharacterCreationSkillGroupProjection group in skillGroups
                     .OrderBy(static item => item.GroupId, StringComparer.Ordinal))
        {
            groups.Add(new XElement("group",
                new XElement("karma", 0),
                new XElement("base", checked(group.Rating - group.GrantedRating)),
                group.IsBroken is bool broken ? new XElement("isbroken", broken.ToString(CultureInfo.InvariantCulture)) : null,
                new XElement("id", StableGuid($"group:{group.GroupId}:{instanceSeed}")),
                new XElement("name", group.Name)));
            AddDelta(deltas, ref order, $"skill-group:{group.GroupId}",
                CharacterCreationFinalizationDeltaKinds.SkillGroup, group.GroupId,
                null, group.Rating.ToString(CultureInfo.InvariantCulture),
                0, 0, group.SourceAnchorIds, group.Name);
            if (group.IsBroken is bool isBroken)
                AddDelta(deltas, ref order, $"skill-group-state:{group.GroupId}",
                    CharacterCreationFinalizationDeltaKinds.SkillGroup, group.GroupId,
                    null, isBroken ? "broken" : "unbroken", 0, 0, group.SourceAnchorIds, group.Name);
        }
        return new XElement("newskills",
            new XElement("skillptsmax", activePointTotal),
            new XElement("skillgrpsmax", skillGroupPointTotal),
            active,
            knowledge,
            new XElement("skilljackknowledgeskills"),
            groups);
    }

    internal static void BuildQualityAndEffectGraph(
        XElement root,
        CharacterCreationQualitiesDraft draft,
        CharacterCreationAttributesDraft attributes,
        ICollection<CharacterCreationFinalizationDelta> deltas,
        ref int order)
        => BuildQualityAndEffectGraph(root, draft.Selections, attributes.CreationKarmaTotal,
            attributes.CreationKarmaUsed, draft.KarmaRemaining, draft.SourceAnchorIds,
            draft.DraftDigest, deltas, ref order);

    internal static void BuildQualityAndEffectGraph(
        XElement root,
        IReadOnlyList<CharacterCreationQualitySelection> selections,
        int creationKarmaTotal,
        int creationKarmaUsed,
        int karmaRemaining,
        IReadOnlyList<string> sourceAnchorIds,
        string instanceSeed,
        ICollection<CharacterCreationFinalizationDelta> deltas,
        ref int order, string? sourceExecutionSchema = null)
    {
        var qualityContainer = new XElement("qualities");
        var improvements = new List<XElement>();
        decimal sourceKarmaTotal = 0;
        foreach (CharacterCreationQualitySelection selection in selections
                     .OrderBy(static item => item.OptionId, StringComparer.Ordinal))
        {
            if (!CharacterCreationLegacySourceProjector.TryBuildQualityGraph(
                    selection,
                    instanceSeed,
                    out XElement[] projectedQualities,
                    out XElement[] projectedImprovements, selection.ResolvedArmCount, sourceExecutionSchema))
                throw new InvalidDataException("Selected Quality source cannot be projected exactly.");
            qualityContainer.Add(projectedQualities);
            improvements.AddRange(projectedImprovements);
            int sourceKarma = selection.CountsAgainstKarma ? selection.KarmaCost : 0;
            sourceKarmaTotal += sourceKarma;
            AddDelta(
                deltas,
                ref order,
                $"quality:{selection.OptionId}",
                CharacterCreationFinalizationDeltaKinds.Quality,
                selection.SourceId.ToString("D", CultureInfo.InvariantCulture),
                null,
                selection.Rating.ToString(CultureInfo.InvariantCulture),
                sourceKarma,
                0,
                selection.SourceAnchorIds, selection.Name);
        }
        // A cap/rebate is a basket rule, not an arbitrary allocation to one quality.
        // Retain the original BP on each legacy row and show the exact profile/basket
        // adjustment separately so the review deltas reconcile with the confirmed pool.
        decimal confirmedKarma = (decimal)creationKarmaTotal
            - creationKarmaUsed - karmaRemaining;
        decimal adjustment = confirmedKarma - sourceKarmaTotal;
        if (adjustment != 0)
            AddDelta(deltas, ref order, "qualities:karma-adjustment",
                CharacterCreationFinalizationDeltaKinds.Build, "qualities-karma-adjustment",
                sourceKarmaTotal.ToString(CultureInfo.InvariantCulture),
                confirmedKarma.ToString(CultureInfo.InvariantCulture), adjustment, 0,
                sourceAnchorIds);
        ReplaceDirect(root, qualityContainer);
        if (improvements.Count != 0)
        {
            XElement improvementContainer = GetOrCreateDirectContainer(root, "improvements");
            improvementContainer.Add(improvements);
        }
    }

    internal static XElement BuildGearGraph(
        CharacterCreationGearDraft draft,
        ICollection<CharacterCreationFinalizationDelta> deltas,
        ref int order)
        => BuildGearGraph(draft.Lines, draft.DraftDigest, deltas, ref order);

    internal static XElement BuildGearGraph(
        IReadOnlyList<CharacterCreationGearLine> lines,
        string instanceSeed,
        ICollection<CharacterCreationFinalizationDelta> deltas,
        ref int order)
    {
        var container = new XElement("gears");
        foreach (CharacterCreationGearLine line in lines
                     .OrderBy(static item => item.OptionId, StringComparer.Ordinal))
        {
            if (!CharacterCreationLegacySourceProjector.TryBuildGear(
                    line,
                    instanceSeed,
                    out XElement projected))
                throw new InvalidDataException("Selected Gear source cannot be projected exactly.");
            container.Add(projected);
            AddDelta(
                deltas,
                ref order,
                $"gear:{line.OptionId}",
                CharacterCreationFinalizationDeltaKinds.Gear,
                line.SourceId.ToString("D", CultureInfo.InvariantCulture),
                null,
                line.Quantity.ToString(CultureInfo.InvariantCulture),
                0,
                line.TotalCost,
                line.SourceAnchorIds, line.Name);
        }
        return container;
    }

    private static XElement BuildSkill(CharacterCreationSkillProjection skill, string draftDigest)
    {
        var node = new XElement("skill",
            new XElement("guid", StableGuid($"skill:{skill.Kind}:{skill.SourceSkillId}:{draftDigest}")),
            new XElement("suid", Guid.TryParse(skill.SourceSkillId, out Guid sourceId)
                ? sourceId
                : Guid.Empty),
            new XElement("isknowledge", skill.Kind == CharacterCreationSkillKinds.Knowledge),
            new XElement("skillcategory", skill.Category),
            new XElement("karma", skill.KarmaLevels),
            new XElement("base", skill.IsNativeLanguage ? 0 : checked(skill.EffectiveRating.GetValueOrDefault()
                - skill.GrantedRating - skill.GroupRating - skill.KarmaLevels)),
            new XElement("notes"));
        if (skill.KarmaSpecialization) node.Add(new XElement("buywithkarma", "True"));
        if (skill.SpecializationName is not null)
        {
            node.Add(new XElement("specs",
                new XElement("spec",
                    new XElement("guid", StableGuid($"spec:{skill.SourceSkillId}:{skill.SpecializationOptionId}:{draftDigest}")),
                    new XElement("name", skill.SpecializationName),
                    new XElement("free", "False"))));
        }
        if (skill.Kind == CharacterCreationSkillKinds.Knowledge)
        {
            node.Add(new XElement("name", skill.Name));
            node.Add(new XElement("type", skill.Category));
            if (skill.IsNativeLanguage)
                node.Add(new XElement("isnativelanguage", "True"));
        }
        return node;
    }

    private static int AttributeOrder(string attributeId) => attributeId switch
    {
        "BOD" => 0, "AGI" => 1, "REA" => 2, "STR" => 3,
        "CHA" => 4, "INT" => 5, "LOG" => 6, "WIL" => 7,
        "EDG" => 8, "MAG" => 9, "MAGAdept" => 10, "RES" => 11,
        "DEP" => 12, "ESS" => 13, _ => 100
    };

    internal static Guid StableGuid(string seed)
    {
        byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(seed));
        Span<byte> guid = stackalloc byte[16];
        bytes.AsSpan(0, 16).CopyTo(guid);
        guid[7] = (byte)((guid[7] & 0x0f) | 0x50);
        guid[8] = (byte)((guid[8] & 0x3f) | 0x80);
        return new Guid(guid);
    }

    private static string? ReadDirect(XElement root, string name)
    {
        XElement[] nodes = root.Elements(name).Take(2).ToArray();
        if (nodes.Length > 1)
            throw new InvalidDataException($"Duplicate {name} node.");
        return nodes.SingleOrDefault()?.Value.Trim();
    }

    internal static void SetDirect(XElement root, string name, string value)
    {
        XElement[] nodes = root.Elements(name).Take(2).ToArray();
        if (nodes.Length > 1)
            throw new InvalidDataException($"Duplicate {name} node.");
        if (nodes.Length == 1)
            nodes[0].Value = value;
        else
            root.Add(new XElement(name, value));
    }

    private static void ReplaceDirect(XElement root, XElement replacement)
    {
        XElement[] nodes = root.Elements(replacement.Name).Take(2).ToArray();
        if (nodes.Length > 1)
            throw new InvalidDataException($"Duplicate {replacement.Name} node.");
        if (nodes.Length == 1)
            nodes[0].ReplaceWith(replacement);
        else
            root.Add(replacement);
    }

    internal static XElement GetOrCreateDirectContainer(XElement root, string name)
    {
        XElement[] nodes = root.Elements(name).Take(2).ToArray();
        if (nodes.Length > 1)
            throw new InvalidDataException($"Duplicate {name} node.");
        if (nodes.Length == 1)
            return nodes[0];
        var created = new XElement(name);
        root.Add(created);
        return created;
    }

    private static void EnsureEmptyOwnedContainer(XElement root, string name)
    {
        XElement[] nodes = root.Elements(name).Take(2).ToArray();
        if (nodes.Length > 1 || nodes.SingleOrDefault()?.Elements().Any() == true)
            throw new InvalidDataException($"Existing {name} graph is not draft-owned.");
    }

    internal static void AddDelta(
        ICollection<CharacterCreationFinalizationDelta> deltas,
        ref int order,
        string deltaId,
        string kind,
        string targetId,
        string? before,
        string? after,
        decimal karmaCost,
        decimal nuyenCost,
        IReadOnlyList<string> anchors,
        string? targetName = null)
    {
        deltas.Add(new CharacterCreationFinalizationDelta(
            ++order,
            deltaId,
            kind,
            targetId,
            before,
            after,
            karmaCost,
            nuyenCost,
            anchors.Distinct(StringComparer.Ordinal).OrderBy(static item => item, StringComparer.Ordinal).ToArray())
        { TargetName = targetName });
    }

    private static string[] Normalize(IEnumerable<string> blockers) => blockers
        .Where(static blocker => !string.IsNullOrWhiteSpace(blocker))
        .Distinct(StringComparer.Ordinal)
        .OrderBy(static blocker => blocker, StringComparer.Ordinal)
        .ToArray();
}
