using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class CharacterCreationPrerequisiteServiceTests
{
    [TestMethod]
    public void Priority_preview_exposes_global_karma_and_base_attribute_grant_without_writing()
    {
        WithWorkspace(
            CharacterCreationBuildMethods.Priority,
            CreateAuthority(CharacterCreationBuildMethods.Priority, ["A", "B", "C", "D", "E"]),
            (store, service, id) =>
            {
                CharacterCreationPrerequisiteState state = Load(service, id);
                Assert.AreEqual(25m, state.CreationKarmaBudget.Total);
                Assert.AreEqual(0m, state.CreationKarmaBudget.Used);
                Assert.AreEqual(25m, state.CreationKarmaBudget.Remaining);
                Assert.IsTrue(state.CreationKarmaBudget.IsExact);
                Assert.IsNull(state.PendingDraft);

                CharacterCreationFoundationResult<CharacterCreationPrerequisitePreview> result =
                    service.Preview(PreviewRequest(
                        state.Binding,
                        Assign("A", "B", "C", "D", "E")));

                Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, result.Outcome);
                Assert.IsNotNull(result.Value);
                Assert.AreEqual(16, result.Value.BaseNormalAttributePoints);
                Assert.IsFalse(result.Value.RequiresMetatypeAttributeAdjustment);
                Assert.AreEqual(10, result.Value.SumToTenUsed);
                Assert.IsTrue(result.Value.CanConfirm);
                WorkspaceStoredDocument unchanged = store.Get(id).Value!;
                Assert.AreEqual(1L, unchanged.ContentRevision);
                Assert.AreEqual(0L, unchanged.SavedRevision);
                Assert.IsNull(unchanged.Document.AuxiliaryState.CharacterCreationPrerequisiteDraft);
            });
    }

    [TestMethod]
    public void Heritage_and_talent_children_are_explicit_and_digest_bound()
    {
        WithWorkspace(
            CharacterCreationBuildMethods.Priority,
            CreateAuthority(CharacterCreationBuildMethods.Priority, ["A", "B", "C", "D", "E"]),
            (_, service, id) =>
            {
                CharacterCreationPrerequisiteState state = Load(service, id);
                IReadOnlyDictionary<string, string> ranks = Assign("A", "E", "B", "C", "D");
                CharacterCreationFoundationResult<CharacterCreationPrerequisitePreview> missing =
                    service.Preview(new CharacterCreationPrerequisitePreviewRequest(
                        state.Binding,
                        ranks));
                CharacterCreationFoundationResult<CharacterCreationPrerequisitePreview> wrong =
                    service.Preview(new CharacterCreationPrerequisitePreviewRequest(
                        state.Binding,
                        ranks)
                    {
                        HeritageSelectionId = "human",
                        TalentSelectionId = "forged"
                    });

                Assert.AreEqual(CharacterCreationFoundationOutcomes.Blocked, missing.Outcome);
                CollectionAssert.Contains(missing.Blockers.ToList(),
                    CharacterCreationPrerequisiteBlockers.HeritageSelectionIncomplete);
                CollectionAssert.Contains(missing.Blockers.ToList(),
                    CharacterCreationPrerequisiteBlockers.TalentSelectionIncomplete);
                Assert.AreEqual(CharacterCreationFoundationOutcomes.Blocked, wrong.Outcome);
                CollectionAssert.Contains(wrong.Blockers.ToList(),
                    CharacterCreationPrerequisiteBlockers.TalentSelectionInvalid);
            });
    }

    [TestMethod]
    public void Heritage_karma_cost_is_spent_in_preview_receipt_and_draft_integrity()
    {
        CharacterCreationPrerequisiteAuthority authority = WithHumanKarmaCost(
            CreateAuthority(CharacterCreationBuildMethods.Priority, ["A", "B", "C", "D", "E"]),
            7);
        WithWorkspace(
            CharacterCreationBuildMethods.Priority,
            authority,
            (store, service, id) =>
            {
                CharacterCreationPrerequisiteState state = Load(service, id);
                IReadOnlyDictionary<string, string> ranks = Assign("A", "E", "B", "C", "D");
                CharacterCreationPrerequisitePreview preview = service.Preview(
                    PreviewRequest(state.Binding, ranks)).Value!;

                Assert.IsTrue(preview.CanConfirm, string.Join(",", preview.Blockers));
                Assert.AreEqual(7m, preview.CreationKarmaBudget.Used);
                Assert.AreEqual(18m, preview.CreationKarmaBudget.Remaining);
                CharacterCreationFoundationResult<CharacterCreationPrerequisiteReceipt> confirmed =
                    service.Confirm(ConfirmRequest(
                        preview.Binding,
                        ranks,
                        preview.PreviewDigest,
                        ExplicitlyConfirmed: true));

                Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, confirmed.Outcome);
                Assert.AreEqual(18, confirmed.Value!.CreationKarmaRemaining);
                WorkspaceStoredDocument persisted = store.Get(id).Value!;
                CharacterCreationPrerequisiteDraft draft = persisted.Document.AuxiliaryState
                    .CharacterCreationPrerequisiteDraft!;
                Assert.AreEqual(7, draft.CreationKarmaUsed);
                Assert.IsTrue(CharacterCreationPrerequisiteDraftIntegrity.IsValidPending(
                    draft,
                    id,
                    persisted.ContentRevision,
                    CharacterCreationFoundationDraftLedgerIntegrity.ComputeRawCharacterXmlDigest(
                        persisted.Document.Content),
                    authority));
                CharacterCreationPrerequisiteDraft forged = draft with
                {
                    CreationKarmaUsed = 0,
                    DraftDigest = string.Empty
                };
                forged = forged with
                {
                    DraftDigest = CharacterCreationPrerequisiteDraftIntegrity.ComputeDigest(forged)
                };
                Assert.IsFalse(CharacterCreationPrerequisiteDraftIntegrity.IsValidPending(
                    forged,
                    id,
                    persisted.ContentRevision,
                    CharacterCreationFoundationDraftLedgerIntegrity.ComputeRawCharacterXmlDigest(
                        persisted.Document.Content),
                    authority));
            });
    }

    [TestMethod]
    public void Unresolved_signed_negative_heritage_cost_remains_a_blocked_disabled_metavariant()
    {
        CharacterCreationPrerequisiteAuthority baseline =
            CreateAuthority(CharacterCreationBuildMethods.Priority, ["A", "B", "C", "D", "E"]);
        CharacterCreationPrerequisiteAuthority safe = AddNegativeOniProjection(baseline);
        WithWorkspace(
            CharacterCreationBuildMethods.Priority,
            safe,
            (_, service, id) =>
            {
                CharacterCreationPrerequisiteState state = Load(service, id);
                CollectionAssert.DoesNotContain(
                    state.Blockers.ToList(),
                    CharacterCreationPrerequisiteBlockers.AuthorityUnavailable);
                CharacterCreationPriorityHeritageOptionProjection oni = FindOni(state.Authority);
                Assert.AreEqual(-4, oni.KarmaCost);
                Assert.IsFalse(oni.IsEnabled);
                CollectionAssert.Contains(
                    oni.Blockers.ToList(),
                    CharacterCreationPrerequisiteBlockers.HeritageSelectionUnsupported);

                IReadOnlyDictionary<string, string> ranks = Assign("C", "E", "A", "B", "D");
                CharacterCreationFoundationResult<CharacterCreationPrerequisitePreview> human =
                    service.Preview(PreviewRequest(state.Binding, ranks));
                Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, human.Outcome);
                Assert.IsTrue(human.Value!.CanConfirm);
                Assert.IsTrue(human.Value.CreationKarmaBudget.Used >= 0);

                CharacterCreationFoundationResult<CharacterCreationPrerequisitePreview> oniResult =
                    service.Preview(new CharacterCreationPrerequisitePreviewRequest(
                        state.Binding,
                        ranks)
                    {
                        HeritageSelectionId = oni.SelectionId,
                        TalentSelectionId = "mundane"
                    });
                Assert.AreEqual(CharacterCreationFoundationOutcomes.Blocked, oniResult.Outcome);
                CollectionAssert.Contains(
                    oniResult.Blockers.ToList(),
                    CharacterCreationPrerequisiteBlockers.HeritageSelectionUnsupported);
                Assert.AreEqual(0m, oniResult.Value!.CreationKarmaBudget.Used);
            });
    }

    [TestMethod]
    public void Negative_heritage_cost_exception_fails_closed_for_enabled_base_and_unbound_tampering()
    {
        CharacterCreationPrerequisiteAuthority baseline =
            CreateAuthority(CharacterCreationBuildMethods.Priority, ["A", "B", "C", "D", "E"]);
        CharacterCreationPrerequisiteAuthority safe = AddNegativeOniProjection(baseline);

        CharacterCreationPrerequisiteAuthority enabledNegativeMetavariant = MutateOni(
            safe,
            option => option with { IsEnabled = true, Blockers = [] });
        CharacterCreationPrerequisiteAuthority disabledNegativeMetatype = MutateOni(
            safe,
            option => option with
            {
                Kind = CharacterCreationPriorityChildKinds.Metatype,
                MetavariantSourceId = null,
                MetavariantName = null
            });
        CharacterCreationPrerequisiteAuthority enabledNegativeMetatype = MutateHeritage(
            baseline,
            "human",
            option => option with { KarmaCost = -4 });
        CharacterCreationPrerequisiteAuthority sourceUnbound = MutateOni(
            safe,
            option => option with { SourceAnchorIds = [] });
        CharacterCreationPrerequisiteAuthority digestUnbound = MutateOni(
            safe,
            option => option with { PriorityChildNodeDigest = string.Empty });
        CharacterCreationPrerequisiteAuthority unsignedTamper = safe with
        {
            Options = safe.Options.Select(option =>
                option.CategoryId == CharacterCreationPriorityCategoryIds.Heritage
                && option.Rank == "C"
                    ? option with
                    {
                        HeritageOptions = option.HeritageOptions.Select(child =>
                            child.SelectionId == "oni-negative"
                                ? child with { KarmaCost = -5 }
                                : child).ToArray()
                    }
                    : option).ToArray()
        };

        foreach (CharacterCreationPrerequisiteAuthority hostile in new[]
                 {
                     enabledNegativeMetavariant,
                     disabledNegativeMetatype,
                     enabledNegativeMetatype,
                     sourceUnbound,
                     digestUnbound,
                     unsignedTamper
                 })
        {
            AssertAuthorityUnavailable(hostile);
        }
    }

    [TestMethod]
    [DataRow(CharacterCreationBuildMethods.Priority)]
    [DataRow(CharacterCreationBuildMethods.SumToTen)]
    public void Source_bound_signed_variant_cost_does_not_poison_catalog_or_approve_an_unsupported_budget(string method)
    {
        var authority = WithStockOniSources(AddNegativeOniProjection(CreateAuthority(method, ["A", "B", "C", "D", "E"])));
        WithWorkspace(method, authority, (store, service, id) =>
        {
            var state = Load(service, id);
            var oni = FindOni(authority);
            Assert.IsTrue(oni.KarmaCost < 0);
            CollectionAssert.DoesNotContain(state.Blockers.ToList(), CharacterCreationPrerequisiteBlockers.AuthorityUnavailable);
            var before = store.Get(id).Value!;
            var ranks = Assign("C", "E", "A", "B", "D");
            var preview = service.Preview(new(state.Binding, ranks)
                { HeritageSelectionId = oni.SelectionId, TalentSelectionId = "mundane" }).Value!;
            Assert.IsFalse(preview.CanConfirm);
            CollectionAssert.Contains(preview.Blockers.ToList(), CharacterCreationPrerequisiteBlockers.HeritageSelectionUnsupported);
            var confirmed = service.Confirm(new(preview.Binding, ranks, preview.PreviewDigest, ExplicitlyConfirmed: true)
                { HeritageSelectionId = oni.SelectionId, TalentSelectionId = "mundane" });
            Assert.AreEqual(CharacterCreationFoundationOutcomes.Blocked, confirmed.Outcome);
            var saved = store.Get(id).Value!;
            Assert.IsNull(saved.Document.AuxiliaryState.CharacterCreationPrerequisiteDraft);
            Assert.AreEqual(before.ContentRevision, saved.ContentRevision);
            Assert.AreEqual(before.Document.Content, saved.Document.Content);
            Assert.AreEqual(before.Document.AuxiliaryStateDigest, saved.Document.AuxiliaryStateDigest);
            Assert.IsTrue(service.Preview(PreviewRequest(state.Binding, ranks)).Value!.CanConfirm);
        });
    }

    [TestMethod]
    public void Signed_variant_cost_rejects_missing_identity_unresolved_grants_and_overflow()
    {
        var authority = WithStockOniSources(AddNegativeOniProjection(
            CreateAuthority(CharacterCreationBuildMethods.Priority, ["A", "B", "C", "D", "E"])));
        foreach (var hostile in new[]
        {
            MutateOni(authority, row => row with { MetavariantSourceId = null }),
            MutateOni(authority, row => row with { MetavariantSourceId = row.MetatypeSourceId }),
            MutateOni(authority, row => row with { MetavariantName = null }),
            MutateOni(authority, row => row with { Kind = CharacterCreationPriorityChildKinds.Metatype }),
            MutateOni(authority, row => row with { RacialQualitySources = null }),
            MutateOni(authority, row => row with { RacialQualitySources = [] }),
            MutateOni(authority, row => row with { KarmaCost = int.MinValue }),
            MutateOni(authority, row => row with { RacialQualitySources = row.RacialQualitySources!
                .Select(source => source with { CanonicalSourceXmlDigest = Digest(99) }).ToArray() })
        }) AssertAuthorityUnavailable(hostile);
    }

    private static CharacterCreationPrerequisiteAuthority WithStockOniSources(CharacterCreationPrerequisiteAuthority authority)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Chummer", "data", "metatypes.xml"))) root = root.Parent;
        Assert.IsNotNull(root);
        string directory = Path.Combine(root.FullName, "Chummer", "data");
        var parent = XDocument.Load(Path.Combine(directory, "metatypes.xml")).Root!.Element("metatypes")!.Elements("metatype")
            .Single(row => row.Element("name")!.Value == "Ork");
        var variant = parent.Element("metavariants")!.Elements("metavariant").Single(row => row.Element("name")!.Value == "Oni");
        var choice = XDocument.Load(Path.Combine(directory, "priorities.xml")).Root!.Element("priorities")!.Elements("priority")
            .Single(row => row.Element("category")!.Value == "Heritage" && row.Element("value")!.Value == "C")
            .Element("metatypes")!.Elements("metatype").Single(row => row.Element("name")!.Value == "Ork")
            .Element("metavariants")!.Elements("metavariant").Single(row => row.Element("name")!.Value == "Oni");
        string rawQualities = File.ReadAllText(Path.Combine(directory, "qualities.xml"));
        string inputsDigest = CharacterCreationMagicResonanceDigest.ComputeUtf8(rawQualities);
        var qualityRows = XDocument.Parse(rawQualities).Root!.Element("qualities")!.Elements("quality").ToArray();
        var sources = variant.Element("qualities")!.Elements().Elements("quality").Select(reference =>
        {
            var source = qualityRows.Single(row => row.Element("name")!.Value == reference.Value);
            string id = source.Element("id")!.Value;
            string xml = source.ToString(SaveOptions.DisableFormatting);
            return new CharacterCreationTalentQualitySource(reference.Value, string.Empty, id, reference.Value,
                source.Element("source")!.Value, source.Element("page")!.Value, inputsDigest,
                CharacterCreationTalentQualitySourceRules.ComputeSourceNodeDigest(inputsDigest, id, xml), xml,
                CharacterCreationMagicResonanceDigest.ComputeUtf8(xml), ["qualities.xml#quality:" + id]);
        }).ToArray();
        return MutateOni(authority, row => row with { IsEnabled = true, Blockers = [],
            MetatypeSourceId = parent.Element("id")!.Value, MetavariantSourceId = variant.Element("id")!.Value,
            KarmaCost = int.Parse(choice.Element("karma")!.Value), RacialQualitySources = sources });
    }

    [TestMethod]
    public void Priority_requires_the_profile_multiset_and_preserves_duplicate_rank_arrays()
    {
        CharacterCreationPrerequisiteAuthority authority = CreateAuthority(
            CharacterCreationBuildMethods.Priority,
            ["B", "C", "D", "E", "E"]);
        WithWorkspace(
            CharacterCreationBuildMethods.Priority,
            authority,
            (_, service, id) =>
            {
                CharacterCreationPrerequisiteState state = Load(service, id);
                CharacterCreationPrerequisitePreview valid = service.Preview(
                    PreviewRequest(
                        state.Binding,
                        Assign("E", "B", "E", "D", "C"))).Value!;
                Assert.IsTrue(valid.CanConfirm);

                CharacterCreationFoundationResult<CharacterCreationPrerequisitePreview> invalid =
                    service.Preview(PreviewRequest(
                        state.Binding,
                        Assign("B", "B", "C", "D", "E")));
                Assert.AreEqual(CharacterCreationFoundationOutcomes.Blocked, invalid.Outcome);
                CollectionAssert.Contains(
                    invalid.Blockers.ToList(),
                    CharacterCreationPrerequisiteBlockers.SelectionInvalid);
            });
    }

    [TestMethod]
    public void Sum_to_ten_accepts_repeated_ranks_only_at_the_exact_weight_total()
    {
        WithWorkspace(
            CharacterCreationBuildMethods.SumToTen,
            CreateAuthority(
                CharacterCreationBuildMethods.SumToTen,
                ["A", "B", "C", "D", "E"]),
            (_, service, id) =>
            {
                CharacterCreationPrerequisiteState state = Load(service, id);
                CharacterCreationPrerequisitePreview repeated = service.Preview(
                    PreviewRequest(
                        state.Binding,
                        Assign("A", "A", "D", "D", "E"))).Value!;
                Assert.AreEqual(10, repeated.SumToTenUsed);
                Assert.IsTrue(repeated.CanConfirm);

                CharacterCreationFoundationResult<CharacterCreationPrerequisitePreview> wrong =
                    service.Preview(PreviewRequest(
                        state.Binding,
                        Assign("A", "A", "E", "E", "E")));
                Assert.AreEqual(CharacterCreationFoundationOutcomes.Blocked, wrong.Outcome);
                CollectionAssert.Contains(
                    wrong.Blockers.ToList(),
                    CharacterCreationPrerequisiteBlockers.SumToTenMismatch);
            });
    }

    [TestMethod]
    public void Confirm_is_atomic_checkpoints_and_leaves_character_xml_unchanged()
    {
        WithWorkspace(
            CharacterCreationBuildMethods.Priority,
            CreateAuthority(CharacterCreationBuildMethods.Priority, ["A", "B", "C", "D", "E"]),
            (store, service, id) =>
            {
                WorkspaceStoredDocument before = store.Get(id).Value!;
                CharacterCreationPrerequisiteState state = Load(service, id);
                CharacterCreationPrerequisitePreview preview = service.Preview(
                    PreviewRequest(
                        state.Binding,
                        Assign("A", "B", "C", "D", "E"))).Value!;

                CharacterCreationFoundationResult<CharacterCreationPrerequisiteReceipt> result =
                    service.Confirm(ConfirmRequest(
                        preview.Binding,
                        Assign("A", "B", "C", "D", "E"),
                        preview.PreviewDigest,
                        ExplicitlyConfirmed: true));

                Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, result.Outcome);
                Assert.IsNotNull(result.Value);
                Assert.IsFalse(result.Value.CharacterDocumentChanged);
                Assert.AreEqual(2L, result.Value.ContentRevision);
                Assert.AreEqual(2L, result.Value.SavedRevision);
                WorkspaceStoredDocument after = store.Get(id).Value!;
                Assert.AreEqual(before.Document.Content, after.Document.Content);
                Assert.IsNotNull(after.Document.AuxiliaryState.CharacterCreationPrerequisiteDraft);
                CharacterCreationPrerequisiteState resumed = Load(service, id);
                Assert.IsTrue(resumed.CanEnterAttributes);
                Assert.IsFalse(resumed.RequiresMetatypeAttributeAdjustment);
                Assert.AreEqual(16, resumed.BaseNormalAttributePoints);
                Assert.AreEqual(16, resumed.EffectiveNormalAttributePoints);
                Assert.AreEqual(1, resumed.TotalSpecialAttributePoints);

                CharacterCreationFoundationResult<CharacterCreationPrerequisitePreview> duplicate =
                    service.Preview(PreviewRequest(
                        resumed.Binding,
                        Assign("A", "B", "C", "D", "E")));
                Assert.AreEqual(CharacterCreationFoundationOutcomes.Blocked, duplicate.Outcome);
                CollectionAssert.Contains(
                    duplicate.Blockers.ToList(),
                    CharacterCreationPrerequisiteBlockers.DraftDuplicate);
                Assert.AreEqual(2L, store.Get(id).Value!.ContentRevision);
            });
    }

    [TestMethod]
    public void Stale_binding_tampered_authority_and_legacy_priority_state_fail_closed()
    {
        CharacterCreationPrerequisiteAuthority authority = CreateAuthority(
            CharacterCreationBuildMethods.Priority,
            ["A", "B", "C", "D", "E"]);
        WithWorkspace(
            CharacterCreationBuildMethods.Priority,
            authority,
            (_, service, id) =>
            {
                CharacterCreationPrerequisiteState state = Load(service, id);
                CharacterCreationPrerequisiteBinding stale = state.Binding with
                {
                    AuthorityDigest = Digest(99)
                };
                CharacterCreationFoundationResult<CharacterCreationPrerequisitePreview> result =
                    service.Preview(PreviewRequest(
                        stale,
                        Assign("A", "B", "C", "D", "E")));
                Assert.AreEqual(CharacterCreationFoundationOutcomes.Conflict, result.Outcome);
                CollectionAssert.Contains(
                    result.Blockers.ToList(),
                    CharacterCreationPrerequisiteBlockers.PrioritiesSourceDrift);
            });

        CharacterCreationPrerequisiteAuthority forged = authority with
        {
            CreationKarmaTotal = 26
        };
        WithWorkspace(
            CharacterCreationBuildMethods.Priority,
            forged,
            (_, service, id) =>
            {
                CharacterCreationPrerequisiteState state = Load(service, id);
                CollectionAssert.Contains(
                    state.Blockers.ToList(),
                    CharacterCreationPrerequisiteBlockers.AuthorityUnavailable);
                Assert.IsFalse(state.CreationKarmaBudget.IsExact);
            });

        WithWorkspace(
            CharacterCreationBuildMethods.Priority,
            authority,
            (_, service, id) =>
            {
                CharacterCreationPrerequisiteState state = Load(service, id);
                CollectionAssert.Contains(
                    state.Blockers.ToList(),
                    CharacterCreationPrerequisiteBlockers.LegacyPriorityStateRequiresImport);
            },
            extraXml: "<priorityattributes>A</priorityattributes>");
    }

    [TestMethod]
    public void Confirmation_requires_explicit_consent_and_a_matching_preview_digest()
    {
        WithWorkspace(
            CharacterCreationBuildMethods.Priority,
            CreateAuthority(CharacterCreationBuildMethods.Priority, ["A", "B", "C", "D", "E"]),
            (store, service, id) =>
            {
                CharacterCreationPrerequisiteState state = Load(service, id);
                IReadOnlyDictionary<string, string> selection = Assign("A", "B", "C", "D", "E");
                CharacterCreationPrerequisitePreview preview = service.Preview(
                    PreviewRequest(state.Binding, selection)).Value!;

                CharacterCreationFoundationResult<CharacterCreationPrerequisiteReceipt> noConsent =
                    service.Confirm(ConfirmRequest(
                        preview.Binding,
                        selection,
                        preview.PreviewDigest,
                        ExplicitlyConfirmed: false));
                CharacterCreationFoundationResult<CharacterCreationPrerequisiteReceipt> tampered =
                    service.Confirm(ConfirmRequest(
                        preview.Binding,
                        selection,
                        Digest(88),
                        ExplicitlyConfirmed: true));

                Assert.AreEqual(CharacterCreationFoundationOutcomes.Invalid, noConsent.Outcome);
                Assert.AreEqual(CharacterCreationFoundationOutcomes.Conflict, tampered.Outcome);
                Assert.AreEqual(1L, store.Get(id).Value!.ContentRevision);
            });
    }

    [TestMethod]
    public void Talent_skill_choices_build_a_typed_plan_contribution_but_never_partially_write()
    {
        const string spellcastingId = "40c72109-8924-45ca-a4d7-255b75e6a6b0";
        const string arcanaId = "74a68a9e-8c5b-4998-8dbb-08c1e768afc3";
        const string exoticMeleeId = "a1366ec2-772d-4f08-8c65-5f79464d975b";
        CharacterCreationPrerequisiteAuthority authority = WithActiveSkillTalentGrant(
            CreateAuthority(CharacterCreationBuildMethods.Priority, ["A", "B", "C", "D", "E"]),
            spellcastingId,
            arcanaId,
            exoticMeleeId);
        WithWorkspace(
            CharacterCreationBuildMethods.Priority,
            authority,
            (store, service, id) =>
            {
                CharacterCreationPrerequisiteState state = Load(service, id);
                IReadOnlyDictionary<string, string> ranks = Assign("A", "E", "B", "C", "D");
                var missingRequest = new CharacterCreationPrerequisitePreviewRequest(
                    state.Binding,
                    ranks)
                {
                    HeritageSelectionId = "human",
                    TalentSelectionId = "adept"
                };
                CharacterCreationFoundationResult<CharacterCreationPrerequisitePreview> missing =
                    service.Preview(missingRequest);
                CollectionAssert.Contains(
                    missing.Blockers.ToList(),
                    CharacterCreationPrerequisiteBlockers.TalentActiveSkillSelectionIncomplete);

                CharacterCreationFoundationResult<CharacterCreationPrerequisitePreview> selected =
                    service.Preview(missingRequest with
                    {
                        TalentActiveSkillSelectionIds = [arcanaId, spellcastingId]
                    });
                Assert.AreEqual(CharacterCreationFoundationOutcomes.Blocked, selected.Outcome);
                CollectionAssert.Contains(
                    selected.Blockers.ToList(),
                    CharacterCreationPrerequisiteBlockers.TalentSelectionUnsupported);
                CharacterCreationTalentGrantPlanContribution plan =
                    selected.Value!.TalentSelection!.GrantPlan!;
                Assert.AreEqual(CharacterCreationPrerequisiteSchemas.TalentGrantPlanV1, plan.Schema);
                Assert.HasCount(2, plan.ActiveSkills);
                Assert.IsEmpty(plan.SkillGroups);
                Assert.AreEqual("active-skill", plan.ActiveSkills[0].TargetKind);
                Assert.AreEqual(arcanaId, plan.ActiveSkills[0].SourceId);
                Assert.AreEqual("Arcana", plan.ActiveSkills[0].CanonicalName);
                Assert.AreEqual(spellcastingId, plan.ActiveSkills[1].SourceId);
                Assert.AreEqual(4, plan.ActiveSkills[0].BaseRating);
                Assert.AreEqual(CharacterCreationTalentGrantImprovementKinds.SkillBase,
                    plan.ActiveSkills[0].ImprovementKind);
                Assert.IsTrue(CharacterCreationFoundationDraftLedgerIntegrity.IsCanonicalDigest(
                    plan.PlanDigest));
                Assert.AreEqual(1L, store.Get(id).Value!.ContentRevision);
                Assert.IsNull(store.Get(id).Value!.Document.AuxiliaryState
                    .CharacterCreationPrerequisiteDraft);

                CharacterCreationFoundationResult<CharacterCreationPrerequisitePreview> forged =
                    service.Preview(missingRequest with
                    {
                        TalentActiveSkillSelectionIds =
                            [spellcastingId, "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"]
                    });
                CollectionAssert.Contains(
                    forged.Blockers.ToList(),
                    CharacterCreationPrerequisiteBlockers.TalentActiveSkillSelectionInvalid);
                Assert.IsNull(forged.Value!.TalentSelection!.GrantPlan,
                    "A mixed valid+forged selection must never expose a partial plan.");

                CharacterCreationFoundationResult<CharacterCreationPrerequisitePreview> exotic =
                    service.Preview(missingRequest with
                    {
                        TalentActiveSkillSelectionIds = [spellcastingId, exoticMeleeId]
                    });
                CollectionAssert.Contains(
                    exotic.Blockers.ToList(),
                    CharacterCreationPrerequisiteBlockers
                        .TalentExoticSkillSpecializationRequired);
                Assert.IsNull(exotic.Value!.TalentSelection!.GrantPlan,
                    "An exotic choice cannot enter a plan without typed specialization authority.");
                Assert.AreEqual(1L, store.Get(id).Value!.ContentRevision);
            });
    }

    [TestMethod]
    public void Confirmed_active_skill_grant_plan_survives_authoritative_reload()
    {
        const string spellcastingId = "40c72109-8924-45ca-a4d7-255b75e6a6b0";
        const string arcanaId = "74a68a9e-8c5b-4998-8dbb-08c1e768afc3";
        CharacterCreationPrerequisiteAuthority authority = EnableOnlyTalentOption(
            WithActiveSkillTalentGrant(
                CreateAuthority(CharacterCreationBuildMethods.Priority, ["A", "B", "C", "D", "E"]),
                spellcastingId,
                arcanaId,
                "a1366ec2-772d-4f08-8c65-5f79464d975b"));
        WithWorkspace(
            CharacterCreationBuildMethods.Priority,
            authority,
            (store, service, id) =>
            {
                CharacterCreationPrerequisiteState state = Load(service, id);
                IReadOnlyDictionary<string, string> ranks = Assign("A", "E", "B", "C", "D");
                var request = new CharacterCreationPrerequisitePreviewRequest(state.Binding, ranks)
                {
                    HeritageSelectionId = "human",
                    TalentSelectionId = "adept",
                    TalentActiveSkillSelectionIds = [arcanaId, spellcastingId]
                };
                CharacterCreationPrerequisitePreview preview = service.Preview(request).Value!;
                Assert.IsTrue(preview.CanConfirm, string.Join(",", preview.Blockers));

                CharacterCreationFoundationResult<CharacterCreationPrerequisiteReceipt> confirmed =
                    service.Confirm(new CharacterCreationPrerequisiteConfirmRequest(
                        preview.Binding,
                        ranks,
                        preview.PreviewDigest,
                        ExplicitlyConfirmed: true)
                    {
                        HeritageSelectionId = request.HeritageSelectionId,
                        TalentSelectionId = request.TalentSelectionId,
                        TalentActiveSkillSelectionIds = request.TalentActiveSkillSelectionIds
                    });

                Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, confirmed.Outcome);
                CharacterCreationPrerequisiteState resumed = Load(service, id);
                Assert.IsTrue(resumed.CanEnterAttributes, string.Join(",", resumed.Blockers));
                Assert.IsFalse(resumed.Blockers.Contains(
                    CharacterCreationPrerequisiteBlockers.DraftInvalid));
                CollectionAssert.AreEqual(
                    new[] { arcanaId, spellcastingId },
                    resumed.PendingDraft!.TalentSelection!.GrantPlan!.ActiveSkills
                        .Select(entry => entry.SelectionId).ToArray());
                WorkspaceStoredDocument persisted = store.Get(id).Value!;
                Assert.AreEqual(2L, persisted.ContentRevision);
                CharacterCreationPrerequisiteDraft forged = resumed.PendingDraft with
                {
                    TalentSelection = resumed.PendingDraft.TalentSelection with
                    {
                        GrantPlan = resumed.PendingDraft.TalentSelection.GrantPlan with
                        {
                            ActiveSkills = null!
                        }
                    },
                    DraftDigest = string.Empty
                };
                forged = forged with
                {
                    DraftDigest = CharacterCreationPrerequisiteDraftIntegrity.ComputeDigest(forged)
                };
                Assert.IsFalse(CharacterCreationPrerequisiteDraftIntegrity.IsValidPending(
                    forged,
                    id,
                    persisted.ContentRevision,
                    CharacterCreationFoundationDraftLedgerIntegrity.ComputeRawCharacterXmlDigest(
                        persisted.Document.Content),
                    authority));
            });
    }

    [TestMethod]
    [DataRow(4)]
    [DataRow(0)]
    public void Confirmed_skill_group_grant_plan_survives_authoritative_reload(int rating)
    {
        CharacterCreationPrerequisiteAuthority authority = EnableOnlyTalentOption(
            WithSkillGroupTalentGrant(
                CreateAuthority(CharacterCreationBuildMethods.Priority, ["A", "B", "C", "D", "E"]), rating: rating));
        CharacterCreationTalentSkillGroupGrantProjection grant = authority.Options.Single(option =>
                option.CategoryId == CharacterCreationPriorityCategoryIds.Talent
                && option.Rank == "E")
            .TalentOptions.Single().SkillGroupGrant!;
        string[] selectionIds = grant.Options.Reverse()
            .Select(option => option.SelectionId).ToArray();
        WithWorkspace(
            CharacterCreationBuildMethods.Priority,
            authority,
            (_, service, id) =>
            {
                CharacterCreationPrerequisiteState state = Load(service, id);
                IReadOnlyDictionary<string, string> ranks = Assign("A", "E", "B", "C", "D");
                var request = new CharacterCreationPrerequisitePreviewRequest(state.Binding, ranks)
                {
                    HeritageSelectionId = "human",
                    TalentSelectionId = "aspected",
                    TalentSkillGroupSelectionIds = selectionIds
                };
                CharacterCreationPrerequisitePreview preview = service.Preview(request).Value!;
                Assert.IsTrue(preview.CanConfirm, string.Join(",", preview.Blockers));

                CharacterCreationFoundationResult<CharacterCreationPrerequisiteReceipt> confirmed =
                    service.Confirm(new CharacterCreationPrerequisiteConfirmRequest(
                        preview.Binding,
                        ranks,
                        preview.PreviewDigest,
                        ExplicitlyConfirmed: true)
                    {
                        HeritageSelectionId = request.HeritageSelectionId,
                        TalentSelectionId = request.TalentSelectionId,
                        TalentSkillGroupSelectionIds = request.TalentSkillGroupSelectionIds
                    });

                Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, confirmed.Outcome);
                CharacterCreationPrerequisiteState resumed = Load(service, id);
                Assert.IsTrue(resumed.CanEnterAttributes, string.Join(",", resumed.Blockers));
                Assert.IsFalse(resumed.Blockers.Contains(
                    CharacterCreationPrerequisiteBlockers.DraftInvalid));
                CollectionAssert.AreEqual(
                    selectionIds,
                    resumed.PendingDraft!.TalentSelection!.GrantPlan!.SkillGroups
                        .Select(entry => entry.SelectionId).ToArray());
                Assert.IsTrue(resumed.PendingDraft.TalentSelection.GrantPlan.SkillGroups.All(entry => entry.BaseRating == rating));
            });
    }

    [TestMethod]
    [DataRow(-1)]
    [DataRow(1)]
    public void Zero_rating_group_choice_rejects_rehashed_rating_not_bound_to_source(int forgedRating)
    {
        var authority = EnableOnlyTalentOption(WithSkillGroupTalentGrant(
            CreateAuthority(CharacterCreationBuildMethods.Priority, ["A", "B", "C", "D", "E"]), rating: 0));
        authority = MutateTalentOption(authority, talent =>
        {
            var grant = talent.SkillGroupGrant!;
            return talent with { SkillGroupGrant = grant with
            {
                BaseRating = forgedRating,
                GrantDigest = CharacterCreationTalentGrantAuthorityDigest.ComputeSkillGroupGrant(
                    grant.Quantity, forgedRating, grant.SkillGroupType, grant.ImprovementKind,
                    grant.RawSelectorType, grant.SelectorTypeSource, grant.RawSelectorTypeQuery,
                    authority.EffectiveSkillsInputsDigest, grant.Options.Select(option => option.SelectionId))
            } };
        });
        AssertAuthorityUnavailable(authority);
    }

    [TestMethod]
    public void Forged_talent_skill_grant_above_projected_three_slot_cap_is_rejected()
    {
        const string arcanaId = "74a68a9e-8c5b-4998-8dbb-08c1e768afc3";
        const string spellcastingId = "40c72109-8924-45ca-a4d7-255b75e6a6b0";
        CharacterCreationPrerequisiteAuthority authority = WithActiveSkillTalentGrant(
            CreateAuthority(CharacterCreationBuildMethods.Priority, ["A", "B", "C", "D", "E"]),
            spellcastingId,
            arcanaId,
            "a1366ec2-772d-4f08-8c65-5f79464d975b");
        string skillsDigest = authority.EffectiveSkillsInputsDigest;
        CharacterCreationPrerequisiteAuthority overSlotLimit = MutateTalentOption(
            authority,
            talent =>
            {
                CharacterCreationTalentActiveSkillGrantProjection grant = talent.ActiveSkillGrant!;
                CharacterCreationTalentActiveSkillChoiceProjection[] options = grant.Options
                    .Concat(
                    [
                        ActiveSkill("33333333-3333-3333-3333-333333333333", "Gymnastics",
                            "Physical Active", "Athletics", Digest(68), skillsDigest),
                        ActiveSkill("44444444-4444-4444-4444-444444444444", "Pistols",
                            "Combat Active", "Firearms", Digest(69), skillsDigest)
                    ])
                    .OrderBy(option => option.CanonicalName, StringComparer.Ordinal)
                    .ThenBy(option => option.SourceId, StringComparer.Ordinal)
                    .ToArray();
                return talent with
                {
                    ActiveSkillGrant = grant with
                    {
                        Quantity = 4,
                        Options = options,
                        GrantDigest = CharacterCreationTalentGrantAuthorityDigest.ComputeActiveGrant(
                            4,
                            grant.BaseRating,
                            grant.SkillType,
                            grant.ImprovementKind,
                            grant.RawSelectorType,
                            grant.SelectorTypeSource,
                            grant.RawSelectorTypeQuery,
                            skillsDigest,
                            options.Select(option => option.SelectionId)),
                        IsSupported = false,
                        Blockers = [CharacterCreationPrerequisiteBlockers
                            .TalentSkillGrantAuthorityUnsupported]
                    }
                };
            });
        WithWorkspace(
            CharacterCreationBuildMethods.Priority,
            overSlotLimit,
            (store, service, id) =>
            {
                CharacterCreationPrerequisiteState state = Load(service, id);
                CollectionAssert.Contains(
                    state.Blockers.ToList(),
                    CharacterCreationPrerequisiteBlockers.AuthorityUnavailable);
                Assert.AreEqual(1L, store.Get(id).Value!.ContentRevision);
            });
    }

    [TestMethod]
    public void Current_corpus_active_rule_types_and_canonical_grouped_alias_pass_authority_validation()
    {
        const string arcanaId = "74a68a9e-8c5b-4998-8dbb-08c1e768afc3";
        const string spellcastingId = "40c72109-8924-45ca-a4d7-255b75e6a6b0";
        CharacterCreationPrerequisiteAuthority baseline = WithActiveSkillTalentGrant(
            CreateAuthority(CharacterCreationBuildMethods.Priority, ["A", "B", "C", "D", "E"]),
            spellcastingId,
            arcanaId,
            "a1366ec2-772d-4f08-8c65-5f79464d975b");
        string skillsDigest = baseline.EffectiveSkillsInputsDigest;
        CharacterCreationTalentActiveSkillGrantProjection sourceGrant = baseline.Options
            .Single(option => option.CategoryId == CharacterCreationPriorityCategoryIds.Talent
                              && option.Rank == "E")
            .TalentOptions.Single().ActiveSkillGrant!;
        CharacterCreationTalentActiveSkillChoiceProjection arcana = sourceGrant.Options.Single(
            option => option.SourceId == arcanaId);
        CharacterCreationTalentActiveSkillChoiceProjection spellcasting = sourceGrant.Options.Single(
            option => option.SourceId == spellcastingId);

        CharacterCreationPrerequisiteAuthority WithRule(
            string type,
            CharacterCreationTalentActiveSkillChoiceProjection[] options,
            string query = "",
            string[]? specificNames = null,
            string? rawType = null,
            string? rawQuery = null,
            bool isSupported = true) =>
            MutateTalentOption(
                baseline,
                talent =>
                {
                    string sourceType = rawType ?? type;
                    string sourceQuery = rawQuery ?? query;
                    string rawTalentNode = ActiveTalentRaw(
                        quantity: 1,
                        rating: sourceGrant.BaseRating,
                        selectorType: sourceType,
                        improvementKind: sourceGrant.ImprovementKind,
                        selectorTypeQuery: sourceQuery,
                        includeSelectorTypeQuery: rawQuery is not null
                                                  || query.Length != 0,
                        specificSkillNames: specificNames);
                    CharacterCreationTalentActiveSkillGrantProjection grant =
                        talent.ActiveSkillGrant! with
                        {
                            Quantity = 1,
                            SkillType = type,
                            Options = options,
                            GrantDigest = CharacterCreationTalentGrantAuthorityDigest.ComputeActiveGrant(
                                1,
                                sourceGrant.BaseRating,
                                type,
                                sourceGrant.ImprovementKind,
                                sourceType,
                                CharacterCreationTalentGrantSelectorTypeSources.SkillType,
                                sourceQuery,
                                skillsDigest,
                                options.Select(option => option.SelectionId)),
                            IsSupported = isSupported,
                            Blockers = isSupported
                                ? []
                                : [CharacterCreationPrerequisiteBlockers
                                    .TalentSkillGrantAuthorityUnsupported],
                            RawSelectorType = sourceType,
                            SelectorTypeSource =
                                CharacterCreationTalentGrantSelectorTypeSources.SkillType,
                            RawSelectorTypeQuery = sourceQuery,
                            SkillTypeQuery = query,
                            SpecificSkillChoiceNames = specificNames ?? []
                        };
                    return talent with
                    {
                        ActiveSkillGrant = grant,
                        PriorityChildNodeDigest = CharacterCreationTalentGrantAuthorityDigest
                            .ComputeRawTalentNode(rawTalentNode),
                        RawTalentNode = rawTalentNode
                    };
                });

        CharacterCreationTalentActiveSkillChoiceProjection[] matrixOptions =
        [
            ActiveSkill("33333333-3333-3333-3333-333333333333", "Computer",
                "Technical Active", "Electronics", Digest(68), skillsDigest),
            ActiveSkill("44444444-4444-4444-4444-444444444444", "Cybercombat",
                "Technical Active", "Cracking", Digest(69), skillsDigest)
        ];
        CharacterCreationPrerequisiteAuthority[] acceptedAuthorities =
        [
            WithRule(CharacterCreationTalentSkillGrantTypes.Default, sourceGrant.Options.ToArray()),
            WithRule(
                CharacterCreationTalentSkillGrantTypes.Default,
                sourceGrant.Options.ToArray(),
                rawType: "unknown"),
            WithRule(
                CharacterCreationTalentSkillGrantTypes.Default,
                sourceGrant.Options.ToArray(),
                rawType: CharacterCreationTalentSkillGrantTypes.Choices),
            WithRule(
                CharacterCreationTalentSkillGrantTypes.Default,
                sourceGrant.Options.ToArray(),
                rawType: "unknown",
                rawQuery: "category = 'Combat Active'"),
            WithRule(
                CharacterCreationTalentSkillGrantTypes.Default,
                sourceGrant.Options.ToArray(),
                rawType: "unknown",
                rawQuery: string.Empty),
            WithRule(
                CharacterCreationTalentSkillGrantTypes.Default,
                sourceGrant.Options.ToArray(),
                rawType: "unknown",
                rawQuery: " "),
            WithRule(
                CharacterCreationTalentSkillGrantTypes.Default,
                sourceGrant.Options.ToArray(),
                rawType: "unknown",
                rawQuery: " category = 'Combat Active' "),
            WithRule(
                CharacterCreationTalentSkillGrantTypes.XPath,
                [],
                query: string.Empty,
                rawQuery: string.Empty,
                isSupported: false),
            WithRule(
                CharacterCreationTalentSkillGrantTypes.XPath,
                [],
                query: " ",
                rawQuery: " ",
                isSupported: false),
            WithRule(
                CharacterCreationTalentSkillGrantTypes.XPath,
                [],
                query: " category = 'Combat Active' ",
                rawQuery: " category = 'Combat Active' ",
                isSupported: false),
            WithRule(CharacterCreationTalentSkillGrantTypes.Matrix, matrixOptions),
            WithRule(
                CharacterCreationTalentSkillGrantTypes.Specific,
                [arcana, spellcasting],
                specificNames: ["Arcana", "Spellcasting"]),
            WithRule(
                CharacterCreationTalentSkillGrantTypes.Specific,
                sourceGrant.Options.ToArray()),
            WithRule(
                CharacterCreationTalentSkillGrantTypes.XPath,
                [arcana],
                CharacterCreationTalentSkillGrantTypes.PinnedXPathPredicate)
        ];
        foreach (CharacterCreationPrerequisiteAuthority authority in acceptedAuthorities)
        {
            WithWorkspace(
                CharacterCreationBuildMethods.Priority,
                authority,
                (_, service, id) =>
                {
                    CharacterCreationPrerequisiteState state = Load(service, id);
                    Assert.IsFalse(state.Blockers.Contains(
                        CharacterCreationPrerequisiteBlockers.AuthorityUnavailable));
                });
        }

        CharacterCreationPrerequisiteAuthority grouped = WithSkillGroupTalentGrant(
            CreateAuthority(CharacterCreationBuildMethods.Priority, ["A", "B", "C", "D", "E"]),
            CharacterCreationTalentSkillGrantTypes.Grouped);
        grouped = MutateTalentOption(
            grouped,
            talent =>
            {
                CharacterCreationTalentSkillGroupGrantProjection grant = talent.SkillGroupGrant!;
                string rawTalentNode = SkillGroupTalentRaw(
                    grant.Quantity,
                    grant.BaseRating,
                    grant.RawSelectorType,
                    grant.ImprovementKind,
                    []);
                return talent with
                {
                    SkillGroupGrant = grant with { RequestedGroupNames = [] },
                    PriorityChildNodeDigest = CharacterCreationTalentGrantAuthorityDigest
                        .ComputeRawTalentNode(rawTalentNode),
                    RawTalentNode = rawTalentNode
                };
            });
        WithWorkspace(
            CharacterCreationBuildMethods.Priority,
            grouped,
            (_, service, id) =>
            {
                CharacterCreationPrerequisiteState state = Load(service, id);
                Assert.IsFalse(state.Blockers.Contains(
                    CharacterCreationPrerequisiteBlockers.AuthorityUnavailable));
            });
    }

    [TestMethod]
    public void Talent_group_choices_are_all_or_nothing_for_mixed_valid_and_forged_ids()
    {
        CharacterCreationPrerequisiteAuthority authority = WithSkillGroupTalentGrant(
            CreateAuthority(CharacterCreationBuildMethods.Priority, ["A", "B", "C", "D", "E"]));
        CharacterCreationTalentSkillGroupGrantProjection grant = authority.Options.Single(option =>
                option.CategoryId == CharacterCreationPriorityCategoryIds.Talent
                && option.Rank == "E")
            .TalentOptions.Single().SkillGroupGrant!;
        string firstId = grant.Options[0].SelectionId;
        string secondId = grant.Options[1].SelectionId;
        WithWorkspace(
            CharacterCreationBuildMethods.Priority,
            authority,
            (store, service, id) =>
            {
                CharacterCreationPrerequisiteState state = Load(service, id);
                IReadOnlyDictionary<string, string> ranks = Assign("A", "E", "B", "C", "D");
                var request = new CharacterCreationPrerequisitePreviewRequest(state.Binding, ranks)
                {
                    HeritageSelectionId = "human",
                    TalentSelectionId = "aspected",
                    TalentSkillGroupSelectionIds = [secondId, firstId]
                };
                CharacterCreationPrerequisitePreview valid = service.Preview(request).Value!;
                Assert.HasCount(2, valid.TalentSelection!.GrantPlan!.SkillGroups);
                Assert.AreEqual(secondId,
                    valid.TalentSelection.GrantPlan.SkillGroups[0].SelectionId);
                Assert.AreEqual(firstId,
                    valid.TalentSelection.GrantPlan.SkillGroups[1].SelectionId);

                CharacterCreationFoundationResult<CharacterCreationPrerequisitePreview> forged =
                    service.Preview(request with
                    {
                        TalentSkillGroupSelectionIds =
                            [firstId, $"skill-group:{new string('a', 64)}"]
                    });
                CollectionAssert.Contains(
                    forged.Blockers.ToList(),
                    CharacterCreationPrerequisiteBlockers.TalentSkillGroupSelectionInvalid);
                Assert.IsNull(forged.Value!.TalentSelection!.GrantPlan,
                    "A mixed valid+forged group selection must never expose a partial plan.");
                Assert.AreEqual(1L, store.Get(id).Value!.ContentRevision);
                Assert.IsNull(store.Get(id).Value!.Document.AuxiliaryState
                    .CharacterCreationPrerequisiteDraft);
            });
    }

    [TestMethod]
    public void Hybrid_talent_selector_lanes_preserve_typed_improvement_kind_all_or_nothing()
    {
        const string spellcastingId = "40c72109-8924-45ca-a4d7-255b75e6a6b0";
        const string arcanaId = "74a68a9e-8c5b-4998-8dbb-08c1e768afc3";
        CharacterCreationPrerequisiteAuthority activeSelector = WithActiveSkillTalentGrant(
            CreateAuthority(CharacterCreationBuildMethods.Priority, ["A", "B", "C", "D", "E"]),
            spellcastingId,
            arcanaId,
            "a1366ec2-772d-4f08-8c65-5f79464d975b",
            CharacterCreationTalentGrantImprovementKinds.SkillGroupBase);
        WithWorkspace(
            CharacterCreationBuildMethods.Priority,
            activeSelector,
            (store, service, id) =>
            {
                CharacterCreationPrerequisiteState state = Load(service, id);
                var request = new CharacterCreationPrerequisitePreviewRequest(
                    state.Binding,
                    Assign("A", "E", "B", "C", "D"))
                {
                    HeritageSelectionId = "human",
                    TalentSelectionId = "adept",
                    TalentActiveSkillSelectionIds = [arcanaId, spellcastingId]
                };
                CharacterCreationTalentGrantPlanContribution plan = service.Preview(request)
                    .Value!.TalentSelection!.GrantPlan!;
                Assert.IsEmpty(plan.SkillGroups);
                CollectionAssert.AreEqual(
                    new[] { "Arcana", "Spellcasting" },
                    plan.ActiveSkills.Select(entry => entry.CanonicalName).ToArray());
                Assert.IsTrue(plan.ActiveSkills.All(entry =>
                    entry.TargetKind == "active-skill"
                    && entry.ImprovementKind ==
                    CharacterCreationTalentGrantImprovementKinds.SkillGroupBase));

                CharacterCreationPrerequisitePreview forged = service.Preview(request with
                {
                    TalentActiveSkillSelectionIds =
                        [arcanaId, "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"]
                }).Value!;
                Assert.IsNull(forged.TalentSelection!.GrantPlan);
                Assert.AreEqual(1L, store.Get(id).Value!.ContentRevision);
                Assert.IsNull(store.Get(id).Value!.Document.AuxiliaryState
                    .CharacterCreationPrerequisiteDraft);
            });

        CharacterCreationPrerequisiteAuthority groupSelector = WithSkillGroupTalentGrant(
            CreateAuthority(CharacterCreationBuildMethods.Priority, ["A", "B", "C", "D", "E"]),
            CharacterCreationTalentSkillGrantTypes.Grouped,
            CharacterCreationTalentGrantImprovementKinds.SkillBase);
        CharacterCreationTalentSkillGroupGrantProjection groupGrant = groupSelector.Options.Single(
                option => option.CategoryId == CharacterCreationPriorityCategoryIds.Talent
                          && option.Rank == "E")
            .TalentOptions.Single().SkillGroupGrant!;
        string firstGroupId = groupGrant.Options[0].SelectionId;
        string secondGroupId = groupGrant.Options[1].SelectionId;
        WithWorkspace(
            CharacterCreationBuildMethods.Priority,
            groupSelector,
            (store, service, id) =>
            {
                CharacterCreationPrerequisiteState state = Load(service, id);
                var request = new CharacterCreationPrerequisitePreviewRequest(
                    state.Binding,
                    Assign("A", "E", "B", "C", "D"))
                {
                    HeritageSelectionId = "human",
                    TalentSelectionId = "aspected",
                    TalentSkillGroupSelectionIds = [secondGroupId, firstGroupId]
                };
                CharacterCreationTalentGrantPlanContribution plan = service.Preview(request)
                    .Value!.TalentSelection!.GrantPlan!;
                Assert.IsEmpty(plan.ActiveSkills);
                CollectionAssert.AreEqual(
                    new[] { "Sorcery", "Conjuring" },
                    plan.SkillGroups.Select(entry => entry.CanonicalName).ToArray());
                Assert.IsTrue(plan.SkillGroups.All(entry =>
                    entry.TargetKind == "skill-group"
                    && entry.ImprovementKind ==
                    CharacterCreationTalentGrantImprovementKinds.SkillBase));

                CharacterCreationPrerequisitePreview forged = service.Preview(request with
                {
                    TalentSkillGroupSelectionIds =
                        [firstGroupId, $"skill-group:{new string('a', 64)}"]
                }).Value!;
                Assert.IsNull(forged.TalentSelection!.GrantPlan);
                Assert.AreEqual(1L, store.Get(id).Value!.ContentRevision);
                Assert.IsNull(store.Get(id).Value!.Document.AuxiliaryState
                    .CharacterCreationPrerequisiteDraft);
            });
    }

    [TestMethod]
    public void Recomputed_outer_authority_digest_cannot_hide_forged_grant_or_group_identity()
    {
        CharacterCreationPrerequisiteAuthority active = WithActiveSkillTalentGrant(
            CreateAuthority(CharacterCreationBuildMethods.Priority, ["A", "B", "C", "D", "E"]),
            "40c72109-8924-45ca-a4d7-255b75e6a6b0",
            "74a68a9e-8c5b-4998-8dbb-08c1e768afc3",
            "a1366ec2-772d-4f08-8c65-5f79464d975b");
        string originalRawTalentNode = active.Options.Single(option =>
                option.CategoryId == CharacterCreationPriorityCategoryIds.Talent
                && option.Rank == "E")
            .TalentOptions.Single().RawTalentNode;
        CharacterCreationPrerequisiteAuthority forgedActiveDigest = MutateTalentOption(
            active,
            talent => talent with
            {
                ActiveSkillGrant = talent.ActiveSkillGrant! with { GrantDigest = Digest(90) }
            });
        AssertAuthorityUnavailable(forgedActiveDigest);

        CharacterCreationPrerequisiteAuthority forgedGrantErasure = MutateTalentOption(
            active,
            talent => talent with
            {
                ActiveSkillGrant = null,
                SkillGroupGrant = null,
                RawTalentNode = string.Empty
            });
        AssertAuthorityUnavailable(forgedGrantErasure);
        WithWorkspace(
            CharacterCreationBuildMethods.Priority,
            forgedGrantErasure,
            (_, service, id) =>
            {
                CharacterCreationPrerequisiteState state = Load(service, id);
                CharacterCreationFoundationResult<CharacterCreationPrerequisitePreview> result =
                    service.Preview(new CharacterCreationPrerequisitePreviewRequest(
                        state.Binding,
                        Assign("A", "E", "B", "C", "D"))
                    {
                        HeritageSelectionId = "human",
                        TalentSelectionId = "adept",
                        TalentActiveSkillSelectionIds =
                        [
                            "74a68a9e-8c5b-4998-8dbb-08c1e768afc3",
                            "40c72109-8924-45ca-a4d7-255b75e6a6b0"
                        ]
                    });
                Assert.IsNotNull(result.Value);
                CollectionAssert.Contains(
                    result.Blockers.ToList(),
                    CharacterCreationPrerequisiteBlockers.AuthorityUnavailable);
                Assert.IsNull(result.Value.TalentSelection?.GrantPlan);
            });

        CharacterCreationPrerequisiteAuthority forgedActiveImprovementDigest = MutateTalentOption(
            active,
            talent =>
            {
                CharacterCreationTalentActiveSkillGrantProjection grant =
                    talent.ActiveSkillGrant!;
                string forgedKind =
                    CharacterCreationTalentGrantImprovementKinds.SkillGroupBase;
                return talent with
                {
                    ActiveSkillGrant = grant with
                    {
                        ImprovementKind = forgedKind,
                        GrantDigest = CharacterCreationTalentGrantAuthorityDigest
                            .ComputeActiveGrant(
                                grant.Quantity,
                                grant.BaseRating,
                                grant.SkillType,
                                forgedKind,
                                grant.RawSelectorType,
                                grant.SelectorTypeSource,
                                grant.RawSelectorTypeQuery,
                                active.EffectiveSkillsInputsDigest,
                                grant.Options.Select(option => option.SelectionId))
                    }
                };
            });
        AssertAuthorityUnavailable(forgedActiveImprovementDigest);
        Assert.AreEqual(originalRawTalentNode, forgedActiveImprovementDigest.Options.Single(option =>
                option.CategoryId == CharacterCreationPriorityCategoryIds.Talent
                && option.Rank == "E")
            .TalentOptions.Single().RawTalentNode);

        CharacterCreationPrerequisiteAuthority forgedSelectorProvenanceDigest =
            MutateTalentOption(
                active,
                talent =>
                {
                    CharacterCreationTalentActiveSkillGrantProjection grant =
                        talent.ActiveSkillGrant!;
                    const string forgedRawType = "ACTIVE";
                    return talent with
                    {
                        ActiveSkillGrant = grant with
                        {
                            RawSelectorType = forgedRawType,
                            GrantDigest = CharacterCreationTalentGrantAuthorityDigest
                                .ComputeActiveGrant(
                                    grant.Quantity,
                                    grant.BaseRating,
                                    grant.SkillType,
                                    grant.ImprovementKind,
                                    forgedRawType,
                                    grant.SelectorTypeSource,
                                    grant.RawSelectorTypeQuery,
                                    active.EffectiveSkillsInputsDigest,
                                    grant.Options.Select(option => option.SelectionId))
                        }
                    };
                });
        AssertAuthorityUnavailable(forgedSelectorProvenanceDigest);
        Assert.AreEqual(originalRawTalentNode, forgedSelectorProvenanceDigest.Options.Single(option =>
                option.CategoryId == CharacterCreationPriorityCategoryIds.Talent
                && option.Rank == "E")
            .TalentOptions.Single().RawTalentNode);

        CharacterCreationPrerequisiteAuthority forgedActiveImprovementKind = MutateTalentOption(
            active,
            talent =>
            {
                CharacterCreationTalentActiveSkillGrantProjection grant =
                    talent.ActiveSkillGrant!;
                const string forgedKind = "SkillRating";
                return talent with
                {
                    ActiveSkillGrant = grant with
                    {
                        ImprovementKind = forgedKind,
                        GrantDigest = CharacterCreationTalentGrantAuthorityDigest
                            .ComputeActiveGrant(
                                grant.Quantity,
                                grant.BaseRating,
                                grant.SkillType,
                                forgedKind,
                                grant.RawSelectorType,
                                grant.SelectorTypeSource,
                                grant.RawSelectorTypeQuery,
                                active.EffectiveSkillsInputsDigest,
                                grant.Options.Select(option => option.SelectionId))
                    }
                };
            });
        AssertAuthorityUnavailable(forgedActiveImprovementKind);

        CharacterCreationPrerequisiteAuthority grouped = WithSkillGroupTalentGrant(
            CreateAuthority(CharacterCreationBuildMethods.Priority, ["A", "B", "C", "D", "E"]));
        CharacterCreationTalentSkillGroupGrantProjection forgedSecondLane = grouped.Options.Single(
                option => option.CategoryId == CharacterCreationPriorityCategoryIds.Talent
                          && option.Rank == "E")
            .TalentOptions.Single().SkillGroupGrant!;
        CharacterCreationPrerequisiteAuthority forgedDualLane = MutateTalentOption(
            active,
            talent => talent with { SkillGroupGrant = forgedSecondLane });
        AssertAuthorityUnavailable(forgedDualLane);
        WithWorkspace(
            CharacterCreationBuildMethods.Priority,
            forgedDualLane,
            (store, service, id) =>
            {
                CharacterCreationPrerequisiteState state = Load(service, id);
                var request = new CharacterCreationPrerequisitePreviewRequest(
                    state.Binding,
                    Assign("A", "E", "B", "C", "D"))
                {
                    HeritageSelectionId = "human",
                    TalentSelectionId = "adept",
                    TalentActiveSkillSelectionIds =
                        ["74a68a9e-8c5b-4998-8dbb-08c1e768afc3",
                            "40c72109-8924-45ca-a4d7-255b75e6a6b0"],
                    TalentSkillGroupSelectionIds = forgedSecondLane.Options
                        .Select(option => option.SelectionId)
                        .ToArray()
                };
                CharacterCreationPrerequisitePreview preview = service.Preview(request).Value!;
                Assert.IsNull(preview.TalentSelection!.GrantPlan);
                CollectionAssert.Contains(
                    preview.Blockers.ToList(),
                    CharacterCreationPrerequisiteBlockers
                        .TalentSkillGrantAuthorityUnsupported);
                Assert.AreEqual(1L, store.Get(id).Value!.ContentRevision);
            });

        CharacterCreationPrerequisiteAuthority missingSkillsDigest = grouped with
        {
            RawSkillsXmlDigest = string.Empty,
            AuthorityDigest = string.Empty
        };
        missingSkillsDigest = missingSkillsDigest with
        {
            AuthorityDigest = CharacterCreationPrerequisiteAuthorityDigest.Compute(
                missingSkillsDigest)
        };
        AssertAuthorityUnavailable(missingSkillsDigest);

        CharacterCreationPrerequisiteAuthority forgedGroupSelection = MutateTalentOption(
            grouped,
            talent =>
            {
                CharacterCreationTalentSkillGroupGrantProjection grant = talent.SkillGroupGrant!;
                CharacterCreationTalentSkillGroupChoiceProjection[] options = grant.Options.ToArray();
                options[0] = options[0] with
                {
                    SelectionId = $"skill-group:{new string('a', 64)}"
                };
                return talent with
                {
                    SkillGroupGrant = grant with
                    {
                        Options = options,
                        GrantDigest = CharacterCreationTalentGrantAuthorityDigest
                            .ComputeSkillGroupGrant(
                                grant.Quantity,
                                grant.BaseRating,
                                grant.SkillGroupType,
                                grant.ImprovementKind,
                                grant.RawSelectorType,
                                grant.SelectorTypeSource,
                                grant.RawSelectorTypeQuery,
                                grouped.EffectiveSkillsInputsDigest,
                                options.Select(option => option.SelectionId))
                    }
                };
            });
        AssertAuthorityUnavailable(forgedGroupSelection);

        CharacterCreationPrerequisiteAuthority forgedGroupDigest = MutateTalentOption(
            grouped,
            talent =>
            {
                CharacterCreationTalentSkillGroupGrantProjection grant = talent.SkillGroupGrant!;
                CharacterCreationTalentSkillGroupChoiceProjection[] options = grant.Options.ToArray();
                string forgedDigest = Digest(91);
                options[0] = options[0] with
                {
                    GroupDigest = forgedDigest,
                    SelectionId = CharacterCreationTalentGrantAuthorityDigest
                        .ComputeSkillGroupSelectionId(forgedDigest)
                };
                return talent with
                {
                    SkillGroupGrant = grant with
                    {
                        Options = options,
                        GrantDigest = CharacterCreationTalentGrantAuthorityDigest
                            .ComputeSkillGroupGrant(
                                grant.Quantity,
                                grant.BaseRating,
                                grant.SkillGroupType,
                                grant.ImprovementKind,
                                grant.RawSelectorType,
                                grant.SelectorTypeSource,
                                grant.RawSelectorTypeQuery,
                                grouped.EffectiveSkillsInputsDigest,
                                options.Select(option => option.SelectionId))
                    }
                };
            });
        AssertAuthorityUnavailable(forgedGroupDigest);
    }

    private static CharacterCreationPrerequisiteState Load(
        ICharacterCreationPrerequisiteService service,
        CharacterWorkspaceId id)
    {
        CharacterCreationFoundationResult<CharacterCreationPrerequisiteState> result =
            service.Load(new CharacterCreationPrerequisiteLoadRequest(id));
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, result.Outcome);
        Assert.IsNotNull(result.Value);
        return result.Value;
    }

    private static CharacterCreationPrerequisitePreviewRequest PreviewRequest(
        CharacterCreationPrerequisiteBinding binding,
        IReadOnlyDictionary<string, string> assignments) =>
        new(binding, assignments)
        {
            HeritageSelectionId = "human",
            TalentSelectionId = "mundane"
        };

    private static CharacterCreationPrerequisiteConfirmRequest ConfirmRequest(
        CharacterCreationPrerequisiteBinding binding,
        IReadOnlyDictionary<string, string> assignments,
        string previewDigest,
        bool ExplicitlyConfirmed) =>
        new(binding, assignments, previewDigest, ExplicitlyConfirmed)
        {
            HeritageSelectionId = "human",
            TalentSelectionId = "mundane"
        };

    private static void WithWorkspace(
        string buildMethod,
        CharacterCreationPrerequisiteAuthority authority,
        Action<FileWorkspaceStore, ICharacterCreationPrerequisiteService, CharacterWorkspaceId> action,
        string extraXml = "")
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            $"chummer-prerequisite-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            FileWorkspaceStore store = new(directory);
            CharacterWorkspaceId id = new("prerequisite-runner");
            Assert.IsTrue(store.CreateWorkspaceDocument(
                id,
                new WorkspaceDocument(CharacterXml(buildMethod, extraXml), RulesetDefaults.Sr5)).Success);
            var service = new CharacterCreationPrerequisiteService(
                store,
                new StubCharacterQueries(),
                new StubSourceResolver(authority));
            action(store, service, id);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string CharacterXml(string buildMethod, string extraXml) =>
        $"<character><name>Prerequisite Runner</name><alias>Priority</alias>"
        + $"<buildmethod>{buildMethod}</buildmethod><created>false</created>"
        + $"<karma>25</karma><nuyen>0</nuyen>{extraXml}</character>";

    internal static IReadOnlyDictionary<string, string> Assign(
        string heritage,
        string talent,
        string attributes,
        string skills,
        string resources) => new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [CharacterCreationPriorityCategoryIds.Heritage] = heritage,
        [CharacterCreationPriorityCategoryIds.Talent] = talent,
        [CharacterCreationPriorityCategoryIds.Attributes] = attributes,
        [CharacterCreationPriorityCategoryIds.Skills] = skills,
        [CharacterCreationPriorityCategoryIds.Resources] = resources
    };

    internal static CharacterCreationPrerequisiteAuthority CreateAuthority(
        string buildMethod,
        IReadOnlyList<string> priorityArray)
    {
        Dictionary<string, int> weights = new(StringComparer.Ordinal)
        {
            ["A"] = 4,
            ["B"] = 3,
            ["C"] = 2,
            ["D"] = 1,
            ["E"] = 0
        };
        CharacterCreationPriorityRankWeight[] rankWeights = weights.Select(pair =>
                new CharacterCreationPriorityRankWeight(
                    pair.Key,
                    pair.Value,
                    [$"priorities.xml#weight:{pair.Key}"]))
            .ToArray();
        Dictionary<string, int> attributePoints = new(StringComparer.Ordinal)
        {
            ["A"] = 24,
            ["B"] = 20,
            ["C"] = 16,
            ["D"] = 14,
            ["E"] = 12
        };
        var options = new List<CharacterCreationPriorityOptionProjection>();
        int sequence = 1;
        foreach (string category in CharacterCreationPriorityCategoryIds.Ordered)
        {
            foreach (string rank in priorityArray.Distinct(StringComparer.Ordinal))
            {
                string id = $"00000000-0000-0000-0000-{sequence:000000000000}";
                CharacterCreationPriorityOptionProjection option = new(
                    category,
                    category,
                    rank,
                    id,
                    $"{category}-{rank}",
                    weights[rank],
                    category == CharacterCreationPriorityCategoryIds.Attributes
                        ? attributePoints[rank]
                        : null,
                    Digest(sequence),
                    [$"priorities.xml#priority:{id}"]);
                if (category == CharacterCreationPriorityCategoryIds.Heritage)
                {
                    option = option with
                    {
                        HeritageOptions = [HumanOption(id)]
                    };
                }
                else if (category == CharacterCreationPriorityCategoryIds.Talent)
                {
                    option = option with
                    {
                        TalentOptions = [MundaneOption(id)]
                    };
                }
                options.Add(option);
                sequence++;
            }
        }
        var authority = new CharacterCreationPrerequisiteAuthority(
            CharacterCreationPrerequisiteSchemas.AuthorityV1,
            "223a11ff-80e0-428b-89a9-6ef1c243b8b6",
            buildMethod,
            25,
            priorityArray.ToArray(),
            "Standard",
            10,
            rankWeights,
            options,
            Digest(41),
            Digest(42),
            Digest(43),
            Digest(44),
            ["settings.xml#setting:test", "priorities.xml"],
            [],
            IsAuthoritative: true,
            AuthorityDigest: string.Empty);
        authority = authority with
        {
            SelectedCustomDataInputsDigest = Digest(47),
            RawMetatypesXmlDigest = Digest(45),
            EffectiveMetatypesInputsDigest = Digest(46),
            MaxNumberMaxAttributesCreate = 1,
            KarmaAttribute = 5,
            AlternateMetatypeAttributeKarma = false,
            ReverseAttributePriorityOrder = false,
            RawSkillsXmlDigest = Digest(60),
            EffectiveSkillsInputsDigest = Digest(61)
        };
        return authority with
        {
            AuthorityDigest = CharacterCreationPrerequisiteAuthorityDigest.Compute(authority)
        };
    }

    private static CharacterCreationPrerequisiteAuthority WithHumanKarmaCost(
        CharacterCreationPrerequisiteAuthority authority,
        int karmaCost)
    {
        CharacterCreationPriorityOptionProjection[] options = authority.Options.Select(option =>
            option.CategoryId == CharacterCreationPriorityCategoryIds.Heritage
                ? option with
                {
                    HeritageOptions = option.HeritageOptions.Select(child => child with
                    {
                        KarmaCost = karmaCost
                    }).ToArray()
                }
                : option).ToArray();
        authority = authority with { Options = options, AuthorityDigest = string.Empty };
        return authority with
        {
            AuthorityDigest = CharacterCreationPrerequisiteAuthorityDigest.Compute(authority)
        };
    }

    private static CharacterCreationPrerequisiteAuthority AddNegativeOniProjection(
        CharacterCreationPrerequisiteAuthority authority)
    {
        CharacterCreationPriorityHeritageOptionProjection oni = new(
            "oni-negative",
            CharacterCreationPriorityChildKinds.Metavariant,
            "33333333-3333-3333-3333-333333333333",
            "44444444-4444-4444-4444-444444444444",
            "Ork",
            "Oni",
            0,
            -4,
            false,
            HumanAttributes(),
            Digest(70),
            Digest(71),
            IsEnabled: false,
            Blockers: [CharacterCreationPrerequisiteBlockers.HeritageSelectionUnsupported],
            SourceAnchorIds:
            [
                "priorities.xml#priority:heritage-c:oni",
                "metatypes.xml#metatype:ork:metavariant:oni"
            ]);
        CharacterCreationPriorityOptionProjection[] options = authority.Options.Select(option =>
            option.CategoryId == CharacterCreationPriorityCategoryIds.Heritage
            && option.Rank == "C"
                ? option with { HeritageOptions = option.HeritageOptions.Append(oni).ToArray() }
                : option).ToArray();
        return Resign(authority with { Options = options });
    }

    private static CharacterCreationPrerequisiteAuthority MutateOni(
        CharacterCreationPrerequisiteAuthority authority,
        Func<CharacterCreationPriorityHeritageOptionProjection,
            CharacterCreationPriorityHeritageOptionProjection> mutation) =>
        MutateHeritage(authority, "oni-negative", mutation);

    private static CharacterCreationPrerequisiteAuthority MutateHeritage(
        CharacterCreationPrerequisiteAuthority authority,
        string selectionId,
        Func<CharacterCreationPriorityHeritageOptionProjection,
            CharacterCreationPriorityHeritageOptionProjection> mutation)
    {
        CharacterCreationPriorityOptionProjection[] options = authority.Options.Select(option =>
            option.CategoryId == CharacterCreationPriorityCategoryIds.Heritage
                ? option with
                {
                    HeritageOptions = option.HeritageOptions.Select(child =>
                        child.SelectionId == selectionId ? mutation(child) : child).ToArray()
                }
                : option).ToArray();
        return Resign(authority with { Options = options });
    }

    private static CharacterCreationPrerequisiteAuthority Resign(
        CharacterCreationPrerequisiteAuthority authority)
    {
        authority = authority with { AuthorityDigest = string.Empty };
        return authority with
        {
            AuthorityDigest = CharacterCreationPrerequisiteAuthorityDigest.Compute(authority)
        };
    }

    private static CharacterCreationPriorityHeritageOptionProjection FindOni(
        CharacterCreationPrerequisiteAuthority authority) => authority.Options.Single(option =>
            option.CategoryId == CharacterCreationPriorityCategoryIds.Heritage
            && option.Rank == "C").HeritageOptions.Single(option =>
            option.SelectionId == "oni-negative");

    private static CharacterCreationTalentActiveSkillChoiceProjection ActiveSkill(
        string sourceId,
        string name,
        string category,
        string? group,
        string sourceNodeDigest,
        string skillsDigest) =>
        new(
            sourceId,
            sourceId,
            name,
            category,
            group,
            sourceNodeDigest,
            skillsDigest,
            [$"skills.xml#skill:{sourceId}"]);

    private static CharacterCreationPrerequisiteAuthority WithActiveSkillTalentGrant(
        CharacterCreationPrerequisiteAuthority authority,
        string skillSourceId,
        string secondSkillSourceId,
        string exoticSkillSourceId,
        string improvementKind = CharacterCreationTalentGrantImprovementKinds.SkillBase)
    {
        string skillsDigest = Digest(61);
        string rawTalentNode = ActiveTalentRaw(
            quantity: 2,
            rating: 4,
            selectorType: CharacterCreationTalentSkillGrantTypes.Active,
            improvementKind: improvementKind);
        CharacterCreationPriorityOptionProjection[] options = authority.Options.Select(option =>
        {
            if (option.CategoryId != CharacterCreationPriorityCategoryIds.Talent
                || option.Rank != "E")
            {
                return option;
            }
            CharacterCreationTalentActiveSkillChoiceProjection skill = new(
                skillSourceId,
                skillSourceId,
                "Spellcasting",
                "Magical Active",
                "Sorcery",
                Digest(62),
                skillsDigest,
                [$"skills.xml#skill:{skillSourceId}"]);
            CharacterCreationTalentActiveSkillChoiceProjection secondSkill = new(
                secondSkillSourceId,
                secondSkillSourceId,
                "Arcana",
                "Pseudo-Magical Active",
                null,
                Digest(65),
                skillsDigest,
                [$"skills.xml#skill:{secondSkillSourceId}"]);
            CharacterCreationTalentActiveSkillChoiceProjection exoticSkill = new(
                exoticSkillSourceId,
                exoticSkillSourceId,
                "Exotic Melee Weapon",
                "Combat Active",
                null,
                Digest(66),
                skillsDigest,
                [$"skills.xml#skill:{exoticSkillSourceId}"])
            {
                IsExotic = true,
                IsEnabled = false,
                Blockers = [CharacterCreationPrerequisiteBlockers
                    .TalentExoticSkillSpecializationRequired]
            };
            CharacterCreationTalentActiveSkillChoiceProjection[] grantOptions =
                [secondSkill, exoticSkill, skill];
            CharacterCreationTalentActiveSkillGrantProjection grant = new(
                Quantity: 2,
                BaseRating: 4,
                SkillType: CharacterCreationTalentSkillGrantTypes.Active,
                Options: grantOptions,
                GrantDigest: CharacterCreationTalentGrantAuthorityDigest.ComputeActiveGrant(
                    2,
                    4,
                    CharacterCreationTalentSkillGrantTypes.Active,
                    improvementKind,
                    CharacterCreationTalentSkillGrantTypes.Active,
                    CharacterCreationTalentGrantSelectorTypeSources.SkillType,
                    string.Empty,
                    skillsDigest,
                    grantOptions.Select(option => option.SelectionId)),
                IsSupported: true,
                Blockers: [],
                SourceAnchorIds: ["priorities.xml#talent:adept", "skills.xml"])
            {
                ImprovementKind = improvementKind,
                RawSelectorType = CharacterCreationTalentSkillGrantTypes.Active,
                SelectorTypeSource = CharacterCreationTalentGrantSelectorTypeSources.SkillType
            };
            CharacterCreationPriorityTalentOptionProjection adept = new(
                "adept",
                "Adept - 6 Magic",
                "Adept",
                0,
                6,
                null,
                null,
                [],
                CharacterCreationTalentGrantAuthorityDigest.ComputeRawTalentNode(rawTalentNode),
                IsEnabled: false,
                Blockers: [CharacterCreationPrerequisiteBlockers.TalentSelectionUnsupported],
                SourceAnchorIds: ["priorities.xml#talent:adept"])
            {
                ActiveSkillGrant = grant,
                RawTalentNode = rawTalentNode
            };
            return option with { TalentOptions = [adept] };
        }).ToArray();
        authority = authority with
        {
            Options = options,
            RawSkillsXmlDigest = Digest(60),
            EffectiveSkillsInputsDigest = skillsDigest,
            AuthorityDigest = string.Empty
        };
        return authority with
        {
            AuthorityDigest = CharacterCreationPrerequisiteAuthorityDigest.Compute(authority)
        };
    }

    private static CharacterCreationPrerequisiteAuthority WithSkillGroupTalentGrant(
        CharacterCreationPrerequisiteAuthority authority,
        string skillGroupType = CharacterCreationTalentSkillGrantTypes.Choices,
        string improvementKind = CharacterCreationTalentGrantImprovementKinds.SkillGroupBase,
        int rating = 4)
    {
        string skillsDigest = authority.EffectiveSkillsInputsDigest;
        CharacterCreationTalentSkillGroupChoiceProjection Group(
            string name,
            params string[] memberIds)
        {
            string[] orderedMembers = memberIds.OrderBy(id => id, StringComparer.Ordinal).ToArray();
            string digest = CharacterCreationTalentGrantAuthorityDigest.ComputeSkillGroup(
                skillsDigest,
                name,
                orderedMembers);
            return new CharacterCreationTalentSkillGroupChoiceProjection(
                CharacterCreationTalentGrantAuthorityDigest.ComputeSkillGroupSelectionId(digest),
                name,
                orderedMembers,
                digest,
                skillsDigest,
                [$"skills.xml#skillgroup:{name}"]);
        }

        CharacterCreationTalentSkillGroupChoiceProjection[] groupOptions =
        [
            Group("Conjuring", "11111111-1111-1111-1111-111111111111"),
            Group("Sorcery", "22222222-2222-2222-2222-222222222222")
        ];
        string compatibilityMarker = string.Equals(
            skillGroupType,
            CharacterCreationTalentSkillGrantTypes.Choices,
            StringComparison.Ordinal)
            ? CharacterCreationTalentSkillGrantTypes.GroupChoiceAliasCompatibility
            : string.Empty;
        string[] sourceAnchors = string.IsNullOrEmpty(compatibilityMarker)
            ? ["priorities.xml#talent:aspected", "skills.xml"]
            :
            [
                "priorities.xml#talent:aspected",
                "skills.xml",
                $"compatibility:{compatibilityMarker}"
            ];
        string rawTalentNode = SkillGroupTalentRaw(
            quantity: 2,
            rating: rating,
            selectorType: skillGroupType,
            improvementKind: improvementKind,
            groupNames: groupOptions.Select(option => option.CanonicalName));
        CharacterCreationTalentSkillGroupGrantProjection grant = new(
            2,
            rating,
            skillGroupType,
            groupOptions,
            CharacterCreationTalentGrantAuthorityDigest.ComputeSkillGroupGrant(
                2,
                rating,
                skillGroupType,
                improvementKind,
                skillGroupType,
                CharacterCreationTalentGrantSelectorTypeSources.SkillGroupType,
                string.Empty,
                skillsDigest,
                groupOptions.Select(option => option.SelectionId)),
            IsSupported: true,
            Blockers: [],
            SourceAnchorIds: sourceAnchors)
        {
            ImprovementKind = improvementKind,
            RawSelectorType = skillGroupType,
            SelectorTypeSource = CharacterCreationTalentGrantSelectorTypeSources.SkillGroupType,
            CompatibilityMarker = compatibilityMarker,
            RequestedGroupNames = groupOptions.Select(option => option.CanonicalName).ToArray()
        };
        CharacterCreationPriorityOptionProjection[] options = authority.Options.Select(option =>
        {
            if (option.CategoryId != CharacterCreationPriorityCategoryIds.Talent
                || option.Rank != "E")
            {
                return option;
            }
            CharacterCreationPriorityTalentOptionProjection aspected = new(
                "aspected",
                "Aspected Magician - 5 Magic",
                "Aspected Magician",
                0,
                5,
                null,
                null,
                [],
                CharacterCreationTalentGrantAuthorityDigest.ComputeRawTalentNode(rawTalentNode),
                IsEnabled: false,
                Blockers: [CharacterCreationPrerequisiteBlockers.TalentSelectionUnsupported],
                SourceAnchorIds: ["priorities.xml#talent:aspected"])
            {
                SkillGroupGrant = grant,
                RawTalentNode = rawTalentNode
            };
            return option with { TalentOptions = [aspected] };
        }).ToArray();
        authority = authority with { Options = options, AuthorityDigest = string.Empty };
        return authority with
        {
            AuthorityDigest = CharacterCreationPrerequisiteAuthorityDigest.Compute(authority)
        };
    }

    private static string ActiveTalentRaw(
        int quantity,
        int rating,
        string selectorType,
        string improvementKind,
        string selectorTypeQuery = "",
        bool includeSelectorTypeQuery = false,
        IReadOnlyList<string>? specificSkillNames = null)
    {
        var talent = new XElement(
            "talent",
            new XElement("name", "Adept - 6 Magic"),
            new XElement("value", "Adept"),
            new XElement("skillqty", quantity),
            new XElement(
                improvementKind == CharacterCreationTalentGrantImprovementKinds.SkillBase
                    ? "skillval"
                    : "skillgroupval",
                rating));
        if (specificSkillNames is not null)
        {
            talent.Add(new XElement(
                "skillchoices",
                specificSkillNames.Select(name => new XElement("skill", name))));
        }
        var type = new XElement("skilltype", selectorType);
        if (includeSelectorTypeQuery || !string.IsNullOrEmpty(selectorTypeQuery))
            type.Add(new XAttribute("xpath", selectorTypeQuery));
        talent.Add(type);
        return talent.ToString(SaveOptions.DisableFormatting);
    }

    private static string SkillGroupTalentRaw(
        int quantity,
        int rating,
        string selectorType,
        string improvementKind,
        IEnumerable<string> groupNames)
    {
        var talent = new XElement(
            "talent",
            new XElement("name", "Aspected Magician - 5 Magic"),
            new XElement("value", "Aspected Magician"),
            new XElement(
                "skillgroupchoices",
                groupNames.Select(name => new XElement("skillgroup", name))),
            new XElement("skillgroupqty", quantity),
            new XElement(
                improvementKind == CharacterCreationTalentGrantImprovementKinds.SkillBase
                    ? "skillval"
                    : "skillgroupval",
                rating),
            new XElement("skillgrouptype", selectorType));
        return talent.ToString(SaveOptions.DisableFormatting);
    }

    private static CharacterCreationPrerequisiteAuthority MutateTalentOption(
        CharacterCreationPrerequisiteAuthority authority,
        Func<CharacterCreationPriorityTalentOptionProjection,
            CharacterCreationPriorityTalentOptionProjection> mutation)
    {
        CharacterCreationPriorityOptionProjection[] options = authority.Options.Select(option =>
            option.CategoryId == CharacterCreationPriorityCategoryIds.Talent
            && option.Rank == "E"
                ? option with { TalentOptions = [mutation(option.TalentOptions.Single())] }
                : option).ToArray();
        authority = authority with { Options = options, AuthorityDigest = string.Empty };
        return authority with
        {
            AuthorityDigest = CharacterCreationPrerequisiteAuthorityDigest.Compute(authority)
        };
    }

    private static CharacterCreationPrerequisiteAuthority EnableOnlyTalentOption(
        CharacterCreationPrerequisiteAuthority authority) =>
        MutateTalentOption(
            authority,
            talent => talent with
            {
                IsEnabled = true,
                Blockers = []
            });

    private static void AssertAuthorityUnavailable(
        CharacterCreationPrerequisiteAuthority authority)
    {
        WithWorkspace(
            CharacterCreationBuildMethods.Priority,
            authority,
            (_, service, id) =>
            {
                CharacterCreationPrerequisiteState state = Load(service, id);
                CollectionAssert.Contains(
                    state.Blockers.ToList(),
                    CharacterCreationPrerequisiteBlockers.AuthorityUnavailable);
            });
    }

    internal static CharacterCreationPriorityHeritageOptionProjection HumanOption(string priorityId) =>
        new(
            "human",
            CharacterCreationPriorityChildKinds.Metatype,
            "a53d885d-a4a4-443d-b6a6-b0a55b0a96c7",
            null,
            "Human",
            null,
            1,
            0,
            false,
            HumanAttributes(),
            Digest(50),
            Digest(51),
            IsEnabled: true,
            Blockers: [],
            SourceAnchorIds: [$"priorities.xml#priority:{priorityId}:heritage:0", "metatypes.xml#metatype:human"]);

    internal static CharacterCreationPriorityTalentOptionProjection MundaneOption(string priorityId) =>
        new(
            "mundane",
            "Mundane",
            "Mundane",
            0,
            null,
            null,
            null,
            [],
            CharacterCreationTalentGrantAuthorityDigest.ComputeRawTalentNode("<talent />"),
            IsEnabled: true,
            Blockers: [],
            SourceAnchorIds: [$"priorities.xml#priority:{priorityId}:talent:0"])
        {
            RawTalentNode = "<talent />"
        };

    internal static CharacterCreationMetatypeAttributeProjection[] HumanAttributes() =>
    [
        new("BOD", 1, 6, 10), new("AGI", 1, 6, 10), new("REA", 1, 6, 10),
        new("STR", 1, 6, 10), new("CHA", 1, 6, 10), new("INT", 1, 6, 10),
        new("LOG", 1, 6, 10), new("WIL", 1, 6, 10), new("EDG", 2, 7, 7),
        new("MAG", 1, 6, 6), new("RES", 1, 6, 6), new("ESS", 0, 6, 6),
        new("DEP", 0, 0, 0)
    ];

    private static string Digest(int value) =>
        "sha256:" + value.ToString("x64");

    private sealed class StubCharacterQueries : ICharacterFileQueries
    {
        public CharacterFileSummary ParseSummary(CharacterDocument document)
        {
            XElement root = XDocument.Parse(document.Content).Root!;
            return new CharacterFileSummary(
                root.Element("name")?.Value ?? string.Empty,
                root.Element("alias")?.Value ?? string.Empty,
                root.Element("metatype")?.Value ?? string.Empty,
                root.Element("buildmethod")?.Value ?? string.Empty,
                string.Empty,
                string.Empty,
                25,
                0,
                bool.TryParse(root.Element("created")?.Value, out bool created) && created);
        }

        public CharacterValidationResult Validate(CharacterDocument document) =>
            new(true, []);
    }

    private sealed class StubSourceResolver : ICharacterSourceDataResolver
    {
        private readonly CharacterCreationPrerequisiteAuthority _authority;

        public StubSourceResolver(CharacterCreationPrerequisiteAuthority authority)
        {
            _authority = authority;
        }

        public ICharacterSourceDataContext TryCreateContext(string characterXml) =>
            new StubSourceContext(_authority);
    }

    private sealed class StubSourceContext : ICharacterSourceDataContext
    {
        private readonly CharacterCreationPrerequisiteAuthority _authority;

        public StubSourceContext(CharacterCreationPrerequisiteAuthority authority)
        {
            _authority = authority;
        }

        public bool TryResolveCreationPrerequisiteAuthority(
            out CharacterCreationPrerequisiteAuthority authority)
        {
            authority = _authority;
            return true;
        }

        public bool TryResolveCyberwareGradeDeviceRating(
            string gradeName,
            string improvementSource,
            out int deviceRating)
        {
            deviceRating = 0;
            return false;
        }

        public bool TryResolveVehicleModBonuses(
            string sourceId,
            string name,
            out CharacterVehicleModSourceBonuses bonuses)
        {
            bonuses = CharacterVehicleModSourceBonuses.Empty;
            return false;
        }
    }
}
