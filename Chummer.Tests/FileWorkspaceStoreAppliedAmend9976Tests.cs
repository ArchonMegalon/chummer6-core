using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Owners9976 = Chummer.Tests.CharacterCreationAttributesServiceTests.AllocationOwners;

namespace Chummer.Tests;

[TestClass]
public sealed partial class FileWorkspaceStoreAppliedAmend9976Tests
{
    [TestMethod]
    public void AppliedAmend9976_AmendOnly_reuses_identical_saved_runner_and_preserves_unknown_coverage()
    {
        using var f = new SavedRunner(false);
        var baseline = f.Export();
        StageAttributeCostAmend(f);
        int thread = Environment.CurrentManagedThreadId;
        int amendObservations = 0, admissions = 0;
        bool observing = false;
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Chummer.Startup.Shell8910",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStarted = activity =>
            {
                if (Environment.CurrentManagedThreadId != thread) return;
                if (activity.OperationName == "rule-update-amend-only") { observing = true; amendObservations++; }
                if (!observing) return;
                if (activity.OperationName == "admission-evaluate") admissions++;
            },
            ActivityStopped = activity =>
            {
                if (Environment.CurrentManagedThreadId == thread && activity.OperationName == "rule-update-amend-only")
                    observing = false;
            }
        };
        ActivitySource.AddActivityListener(listener);
        using var review = f.Service.ReviewAuthoredUpdate(f.Owners.Capture(), baseline.Binding, f.Resolver());
        Assert.IsNotNull(review.UpdatePreview, string.Join(",", review.Result.Blockers ?? []));
        var amend = review.UpdatePreview.AmendOnly;
        Assert.IsNotNull(amend, review.UpdatePreview.AmendOnlyUnavailableReason);
        Assert.IsNull(review.UpdatePreview.AmendOnlyUnavailableReason);
        Assert.AreSame(review.UpdatePreview.Calculated, amend, "Reuse the exact already calculated saved runner.");
        Assert.AreEqual(1, amendObservations);
        Assert.AreEqual(0, admissions, "Identical admitted inputs do not need another fourteen-domain calculation.");
        AssertAttributeCostAmend(amend);
        Assert.AreEqual(amend.Before.Binding.CharacterDigest, amend.After.Binding.CharacterDigest);
        Assert.AreEqual(amend.Before.Binding.AuxiliaryDigest, amend.After.Binding.AuxiliaryDigest);
        var nativeRating = amend.After.Sections.Single(s => s.Section == CharacterRuleEffectSection.Skills)
            .Values.Single(v => v.Metric == CharacterRuleEffectMetric.Rating);
        Assert.AreEqual(CharacterRuleEffectValueState.Unavailable, nativeRating.State);
        Assert.IsNull(nativeRating.Number, "A native language's unavailable numeric rating is not zero.");
        Assert.IsFalse(string.IsNullOrWhiteSpace(nativeRating.UnavailableReason));
        Assert.IsFalse(amend.IsComplete);
        CollectionAssert.AreEqual(baseline.ExportPrivateBytes(), f.Export().ExportPrivateBytes());
        Assert.AreEqual(0, f.Service.ListUpdateAlternatives(f.Owners.Capture(), f.Id).Count);
    }

    [TestMethod]
    public void AppliedAmend9976_AmendOnly_isolates_incoming_skill_purchase_from_the_source_change()
    {
        using var f = new SavedRunner(false, createImport: sources =>
        {
            var character = XElement.Parse(CreatePriorityImport10101(sources,
                fundAthletics: true, includeExplicitMember: true));
            character.SetElementValue("karma", 100);
            return character.ToString(SaveOptions.DisableFormatting);
        });
        var baseline = f.Export();
        var incomingStore = FileWorkspaceStore.CreateWithRetainedRuleSources(f.State + "-incoming", f.Queries,
            new FileWorkspaceStore.OriginTrustDomain(f.Trust));
        var incomingService = new WorkspacePrivateRuleSourceClosureRestoreService(incomingStore, f.Owners,
            f.Queries, reviewLifetime: TimeSpan.FromMinutes(30));
        var stamp = f.Owners.Capture();
        using (var import = incomingService.Review(stamp, baseline.ExportPrivateBytes(), baseline.Binding))
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, incomingService.Confirm(import, true).Outcome);
        var saved = incomingStore.WithCurrentRuleEnvironment(f.Owners, stamp, f.Id, (current, _) => current);
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            var catalog = incomingStore.ReadWizardAdvancement(f.Owners, stamp, lease!, f.Id,
                saved.ContentRevision, attributes: false);
            Assert.AreEqual(WorkspaceWizardOutcome.Available, catalog.Outcome, catalog.Error);
            var skill = catalog.ActiveSkills.Single(row => row.Name == "Pistols");
            Assert.IsTrue(skill.CanAdvance);
            var purchase = new WorkspaceActiveSkillAdvance(skill, skill.RuleDigest, true, Guid.NewGuid(),
                new DateTime(2026, 12, 14, 12, 0, 0, DateTimeKind.Unspecified));
            var request = new WorkspaceWizardRequest(f.Id, saved.ContentRevision,
                WorkspaceWizardTransaction.OperationIdentity(f.Id, saved.ContentRevision, purchase), purchase);
            var preview = incomingStore.PreviewWizardMutation(f.Owners, stamp, lease!, request);
            Assert.AreEqual(WorkspaceWizardOutcome.Available, preview.Outcome, preview.Error);
            Assert.IsNotNull(preview.Command);
            var committed = incomingStore.CommitWizardMutation(f.Owners, stamp, lease!, preview.Command!);
            Assert.AreEqual(WorkspaceWizardOutcome.Applied, committed.Outcome, committed.Error);
        }
        var incomingBaseline = incomingStore.ExportCurrentRuleEnvironmentClosure(f.Owners, stamp, f.Id,
            WorkspacePrivateRuleSourceClosureBinding.MaximumBytes, f.Resolver());
        StageAttributeCostAmend(f);
        var incoming = incomingStore.AuthorCurrentRuleEnvironmentUpdate(f.Owners, stamp, incomingBaseline.Binding, f.Resolver());
        // The comparison must work from retained bytes, including recapturing the old character.
        Directory.Move(f.Sources, f.Sources + "-offline");
        using var review = f.Service.ReviewUpdate(stamp, incoming.ExportPrivateBytes(), incoming.Binding, f.Resolver());
        Assert.IsNotNull(review.UpdatePreview, string.Join(",", review.Result.Blockers ?? []));
        var complete = review.UpdatePreview.Calculated;
        var amend = review.UpdatePreview.AmendOnly;
        Assert.IsNotNull(complete);
        Assert.IsNotNull(amend, review.UpdatePreview.AmendOnlyUnavailableReason);
        Assert.IsNull(review.UpdatePreview.AmendOnlyUnavailableReason);
        AssertAttributeCostAmend(complete);
        AssertAttributeCostAmend(amend);
        Assert.AreEqual(2m, PistolsRating(complete.Before));
        Assert.AreEqual(3m, PistolsRating(complete.After));
        Assert.AreEqual(2m, PistolsRating(amend.Before));
        Assert.AreEqual(2m, PistolsRating(amend.After));
        Assert.IsTrue(complete.Changes.Any(c => c.Section == CharacterRuleEffectSection.Skills
            && c.Before?.Label == "Pistols" && c.Before.Metric == CharacterRuleEffectMetric.LearnedRating));
        Assert.IsFalse(amend.Changes.Any(c => c.Section == CharacterRuleEffectSection.Skills));
        Assert.AreEqual(complete.Before.Binding, amend.Before.Binding);
        Assert.AreEqual(amend.Before.Binding.CharacterDigest, amend.After.Binding.CharacterDigest);
        Assert.AreEqual(amend.Before.Binding.AuxiliaryDigest, amend.After.Binding.AuxiliaryDigest);
        Assert.AreEqual(amend.Before.Binding.ContentRevision, amend.After.Binding.ContentRevision);
        Assert.AreEqual(amend.Before.Binding.SavedRevision, amend.After.Binding.SavedRevision);
        Assert.AreNotEqual(complete.Before.Binding.CharacterDigest, complete.After.Binding.CharacterDigest);
        Assert.AreNotEqual(complete.Before.Binding.AuxiliaryDigest, complete.After.Binding.AuxiliaryDigest);
        Assert.AreEqual(complete.After.Binding.RequiredPackageSetDigest, amend.After.Binding.RequiredPackageSetDigest);
        CollectionAssert.AreEqual(complete.SourceChanges.ToArray(), amend.SourceChanges.ToArray());
        AssertOriginalRuleUpdateDigest(review, incoming);
        CollectionAssert.AreEqual(baseline.ExportPrivateBytes(), f.Export().ExportPrivateBytes());
        Assert.AreEqual(0, f.Service.ListUpdateAlternatives(stamp, f.Id).Count);

        static decimal? PistolsRating(CharacterRuleEffectProjection projection)
            => projection.Sections.Single(s => s.Section == CharacterRuleEffectSection.Skills).Values
                .Single(v => v.Label == "Pistols" && v.Metric == CharacterRuleEffectMetric.LearnedRating).Number;
    }

    [DataTestMethod]
    [DataRow("cancel")]
    [DataRow("source")]
    [DataRow("expiry")]
    public void AppliedAmend9976_AmendOnly_final_fences_refuse_changes_during_projection(string change)
    {
        using var f = new SavedRunner(false);
        var baseline = f.Export();
        StageAttributeCostAmend(f);
        var clock = new ReviewClock();
        var service = new WorkspacePrivateRuleSourceClosureRestoreService(f.Store, f.Owners, f.Queries,
            clock, reviewLifetime: TimeSpan.FromMinutes(30));
        using var cancellation = new CancellationTokenSource();
        bool changed = false;
        int thread = Environment.CurrentManagedThreadId;
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Chummer.Startup.Shell8910",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity =>
            {
                if (Environment.CurrentManagedThreadId != thread || changed
                    || activity.OperationName != "rule-update-amend-only") return;
                changed = true;
                if (change == "cancel") cancellation.Cancel();
                else if (change == "expiry") clock.Now += TimeSpan.FromHours(1);
                else StageAttributeCostAmend(f, 7);
            }
        };
        ActivitySource.AddActivityListener(listener);
        using var review = service.ReviewAuthoredUpdate(f.Owners.Capture(), baseline.Binding, f.Resolver(), cancellation.Token);
        Assert.IsTrue(changed, "Exercise the final fence after amend-only calculation.");
        Assert.IsNull(review.UpdatePreview, "Cancellation and stale inputs must refuse the whole review.");
        if (change == "cancel") CollectionAssert.Contains(review.Result.Blockers!.ToArray(), "rule-update-canceled");
        Assert.AreNotEqual(WorkspaceContinuationRestoreOutcome.Applied, service.Confirm(review, true).Outcome);
        CollectionAssert.AreEqual(baseline.ExportPrivateBytes(), f.Export().ExportPrivateBytes());
        Assert.AreEqual(0, service.ListUpdateAlternatives(f.Owners.Capture(), f.Id).Count);
    }

    [TestMethod]
    public void AppliedAmend9976_AmendOnly_unowned_or_null_inputs_have_explicit_unavailable_coverage()
    {
        using var f = new SavedRunner(false);
        var baseline = f.Export();
        var decoded = WorkspacePrivateRuleSourceClosure.DecodeForRestore(baseline.ExportPrivateBytes(), baseline.Binding,
            f.Queries, default);
        Assert.IsTrue(PrivateCurrentRuleEnvironmentAdmission.TryAdmit(decoded, f.Queries, default,
            out var admission, out var blockers), string.Join(",", blockers));
        Assert.IsNotNull(admission);
        var branch = admission.CompareCalculatedUpdateFrom(admission, default);
        Assert.IsNotNull(branch);
        Assert.IsNull(admission.CompareAmendOnlyFrom(admission, branch, out var reason, default));
        Assert.AreEqual("amend-only-isolated-calculation-unavailable", reason);
        Assert.IsNull(admission.CompareAmendOnlyFrom(null, null, out reason, default));
        Assert.AreEqual("amend-only-isolated-calculation-unavailable", reason);
        Assert.ThrowsExactly<OperationCanceledException>(() => admission.CompareAmendOnlyFrom(admission, branch,
            out _, new CancellationToken(true)));
        CollectionAssert.AreEqual(baseline.ExportPrivateBytes(), f.Export().ExportPrivateBytes());
    }

    private static void StageAttributeCostAmend(SavedRunner f, int multiplier = 6)
    {
        f.StageAmend();
        string path = Path.Combine(f.Sources, "data", "settings-all-sources.xml");
        var settings = XDocument.Load(path);
        // The shared data contains a separate cost table per build method.
        var priority = settings.Descendants("setting").Single(row =>
            row.Element("id")?.Value == CharacterCreationBootstrapProfiles.PrioritySettingsProfileId);
        priority.Elements("karmacost").Elements("karmaattribute").Single().Value =
            multiplier.ToString(System.Globalization.CultureInfo.InvariantCulture);
        settings.Save(path);
    }

    private static void AssertAttributeCostAmend(CharacterRuleEffectComparisonDisplay display)
    {
        string body = new CharacterCareerAttributeIdentity("BOD", CharacterCareerAttributeKind.Normal).ToString();
        var change = display.Changes.Single(c => c.Section == CharacterRuleEffectSection.Profile
            && c.Before?.Entity == body && c.Before.Metric == CharacterRuleEffectMetric.KarmaCost);
        Assert.AreEqual(CharacterRuleEffectValueState.Known, change.Before!.State);
        Assert.AreEqual(CharacterRuleEffectValueState.Known, change.After!.State);
        Assert.AreEqual(10m, change.Before.Number);
        Assert.AreEqual(12m, change.After.Number);
    }

    // The pre-AmendOnly display shape is deliberately frozen here. New display
    // fields must not change the existing review/confirmation hash contract.
    private sealed record OriginalRuleUpdatePreview(WorkspaceCurrentRuleEnvironmentBinding Current,
        WorkspaceCurrentRuleEnvironmentBinding Incoming, IReadOnlyList<string> Effects, string Explanation)
    {
        public CharacterRuleEffectComparisonDisplay? Calculated { get; init; }
        public long? NewLocalRevision { get; init; }
        public bool RestoresSavedAlternative { get; init; }
    }

    private static void AssertOriginalRuleUpdateDigest(WorkspacePrivateRuleSourceClosureRestoreReview review,
        WorkspacePrivateRuleSourceClosure incoming)
    {
        var preview = review.UpdatePreview!;
        var original = review.UpdateOriginal!;
        string expected = CharacterCreationFinalizationDigest.Compute(new
        {
            Contract = "chummer.reviewed-rule-update/v1", Operation = review.OperationId, Owner = review.Owner,
            Target = review.Result.Target, RecordDigest = review.TargetRecordDigest, Incoming = review.Binding,
            Original = original.Binding, Decision = PrivateRuleUpdateOriginal.Decision,
            IncomingBytes = Convert.ToHexStringLower(SHA256.HashData(incoming.ExportPrivateBytes())),
            OriginalBytes = Convert.ToHexStringLower(SHA256.HashData(original.Bytes)),
            Preview = new OriginalRuleUpdatePreview(preview.Current, preview.Incoming, preview.Effects, preview.Explanation)
            {
                Calculated = preview.Calculated, NewLocalRevision = preview.NewLocalRevision,
                RestoresSavedAlternative = preview.RestoresSavedAlternative
            },
            LocalResolution = review.LocalResolution?.Binding, AlternativeOperation = review.AlternativeOperation
        });
        Assert.AreEqual(expected["sha256:".Length..], review.AdmissionDigest);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Priority_funded_group_finalization_rejects_generic_sparse_write_and_reopens_native_archive(bool includeExplicitMember)
    {
        using var f = new SavedRunner(false, createImport: sources =>
            CreatePriorityImport10101(sources, fundAthletics: true,
                includeExplicitMember: includeExplicitMember, verifyFinalizationBoundary: true));
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Priority_funded_group_members_survive_import_and_retained_source_reopen(bool includeExplicitMember)
    {
        string? imported = null;
        using var f = new SavedRunner(false, createImport: sources =>
            imported = CreatePriorityImport10101(sources, fundAthletics: true, includeExplicitMember: includeExplicitMember));
        // SavedRunner imports only the finalized XML, then reviews and confirms
        // local capture through the production retained-source admission path.
        var admitted = f.ReadCurrent();
        Assert.AreEqual(imported, admitted.Document.Content);
        Assert.IsNull(admitted.Document.AuxiliaryState.CharacterCreationSkillsDraft);
        Assert.IsNull(admitted.Document.AuxiliaryState.CharacterCreationFinalizationArchive);
        var closure = f.Export();
        string auxiliary = JsonSerializer.Serialize(admitted.Document.AuxiliaryState);
        Directory.Move(f.Sources, f.Sources + "-offline");
        f.Reopen();
        var reopened = f.ReadCurrent();
        Assert.AreEqual(imported, reopened.Document.Content);
        Assert.AreEqual(auxiliary, JsonSerializer.Serialize(reopened.Document.AuxiliaryState));
        CollectionAssert.AreEqual(closure.ExportPrivateBytes(), f.Export().ExportPrivateBytes());
    }

    [TestMethod]
    public void Portable_export_cancellation_reaches_retained_rule_admission()
    {
        using var f = new SavedRunner(false);
        using var cancellation = new CancellationTokenSource();
        bool canceledDuringAdmission = false;
        int domainsStartedAfterCancellation = 0;
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Chummer.Startup.Shell8910",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStarted = activity =>
            {
                if (!canceledDuringAdmission && activity.OperationName == "admission-evaluate")
                {
                    canceledDuringAdmission = true;
                    cancellation.Cancel();
                }
                else if (canceledDuringAdmission
                    && (activity.OperationName.StartsWith("admission-catalog-", StringComparison.Ordinal)
                        || activity.OperationName.StartsWith("admission-execute-", StringComparison.Ordinal)))
                    domainsStartedAfterCancellation++;
            }
        };
        ActivitySource.AddActivityListener(listener);
        Assert.ThrowsExactly<OperationCanceledException>(() => f.Store.ExportCurrentRuleEnvironmentClosure(
            f.Owners, f.Owners.Capture(), f.Id, WorkspacePrivateRuleSourceClosureBinding.MaximumBytes,
            f.Resolver(), Chummer5aLegacyImportCompatibility.ProfileV2, cancellation.Token));
        Assert.IsTrue(canceledDuringAdmission);
        Assert.AreEqual(0, domainsStartedAfterCancellation);
    }

    [DataTestMethod]
    [DataRow(false, 80)]
    [DataRow(true, 50)]
    public void AppliedAmend9976_Stored_author_review_confirm_reopen_retains_original(bool reverse, int expectedCost)
    {
        using var f = new SavedRunner(reverse, authenticatedHistory: true);
        var original = f.Export();
        var ordinary = f.Store.Get(f.Id);
        Assert.AreEqual(WorkspaceOperationOutcome.Unavailable, ordinary.Outcome);
        Assert.IsNull(ordinary.Value);
        var before = f.ReadCurrent();
        Assert.AreEqual(10m, f.Quote());
        f.StageAmend();
        // Ambient edit cannot silently refresh an ordinary export.
        CollectionAssert.AreEqual(original.ExportPrivateBytes(), f.Export().ExportPrivateBytes());
        var candidate = f.Store.AuthorCurrentRuleEnvironmentUpdate(f.Owners, f.Owners.Capture(),
            original.Binding, f.Resolver());
        Assert.AreEqual(original.Binding.ContinuationDigest, candidate.Binding.ContinuationDigest);
        Assert.AreNotEqual(original.Binding.CurrentEnvironmentDigest, candidate.Binding.CurrentEnvironmentDigest);
        Assert.AreEqual(before.Document.Content, candidate.ExportContinuation().Snapshot.Workspace.Document.Content);
        using var review = f.Service.ReviewAuthoredUpdate(f.Owners.Capture(), original.Binding, f.Resolver());
        Assert.IsNotNull(review.UpdatePreview, string.Join(",", review.Result.Blockers ?? []));
        Assert.IsNotNull(review.UpdatePreview.AmendOnly, review.UpdatePreview.AmendOnlyUnavailableReason);
        Assert.IsTrue(review.UpdatePreview.NewLocalRevision is long newRevision && newRevision > before.ContentRevision);
        var result = f.Service.Confirm(review, true);
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, result.Outcome, string.Join(",", result.Blockers ?? []));
        Assert.AreEqual(WorkspaceRuleUpdateState.CommittedUpdate, result.RuleUpdate?.State);
        var alternatives = f.Service.ListUpdateAlternatives(f.Owners.Capture(), f.Id);
        var originalAlternative = alternatives.Single(row => row.Binding == original.Binding);
        Assert.AreEqual((decimal)expectedCost, f.Quote());
        var after = f.ReadCurrent();
        Assert.AreEqual(before.Document.Content, after.Document.Content);
        Assert.AreEqual(JsonSerializer.Serialize(before.Document.AuxiliaryState), JsonSerializer.Serialize(after.Document.AuxiliaryState));
        Assert.AreEqual(after.ContentRevision, after.SavedRevision);
        var updated = f.Export();
        // Verify the previous authenticated prefix remains byte-for-byte intact.
        var oldDecoded = WorkspacePrivateRuleSourceClosure.DecodeForRestore(original.ExportPrivateBytes(), original.Binding, f.Queries, default);
        var newDecoded = WorkspacePrivateRuleSourceClosure.DecodeForRestore(updated.ExportPrivateBytes(), updated.Binding, f.Queries, default);
        var oldHistory = oldDecoded.AuthenticatedHistory!.Transitions;
        var newHistory = newDecoded.AuthenticatedHistory!.Transitions;
        Assert.AreEqual(oldHistory.Length + 1, newHistory.Length);
        CollectionAssert.AreEqual(JsonSerializer.SerializeToUtf8Bytes(oldHistory),
            JsonSerializer.SerializeToUtf8Bytes(newHistory[..^1]));
        Assert.IsTrue(oldDecoded.Captures.Keys.All(newDecoded.Captures.ContainsKey));
        CheckTransport(updated);
        CheckHistoryFramingRefusals(updated, f.Queries);
        Directory.Delete(f.Sources, true);
        f.Reopen(); // Reconstruct store + trust domain; all source reads must be retained.
        Assert.AreEqual((decimal)expectedCost, f.Quote());
        CollectionAssert.AreEqual(updated.ExportPrivateBytes(), f.Export().ExportPrivateBytes());
        // The retained alternative is executable and can be explicitly restored.
        using var restore = f.Service.ReviewUpdateAlternative(f.Owners.Capture(), f.Id,
            originalAlternative.OperationId, f.Resolver());
        Assert.IsNotNull(restore.UpdatePreview, string.Join(",", restore.Result.Blockers ?? []));
        Assert.IsNotNull(restore.UpdatePreview.AmendOnly, restore.UpdatePreview.AmendOnlyUnavailableReason);
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, f.Service.Confirm(restore, true).Outcome);
        f.Reopen();
        Assert.AreEqual(10m, f.Quote());
        Assert.AreEqual(before.Document.Content, f.ReadCurrent().Document.Content);
    }

    [TestMethod]
    public void AppliedAmend9976_Refuses_stale_source_owner_cancel_expiry_and_baseline()
    {
        using var f = new SavedRunner(false);
        var baseline = f.Export();
        f.StageAmend();
        using (var canceled = f.Service.ReviewAuthoredUpdate(f.Owners.Capture(), baseline.Binding, f.Resolver()))
        {
            Assert.IsNotNull(canceled.UpdatePreview);
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Canceled, f.Service.Confirm(canceled, false).Outcome);
        }
        using (var canceledToken = new CancellationTokenSource())
        {
            canceledToken.Cancel();
            using var refused = f.Service.ReviewAuthoredUpdate(f.Owners.Capture(), baseline.Binding, f.Resolver(), canceledToken.Token);
            Assert.IsNull(refused.UpdatePreview);
        }
        using (var changedSource = f.Service.ReviewAuthoredUpdate(f.Owners.Capture(), baseline.Binding, f.Resolver()))
        {
            Assert.IsNotNull(changedSource.UpdatePreview);
            string path = Path.Combine(f.Sources, "customdata", "Second", "amend_gear.xml");
            string bytes = File.ReadAllText(path);
            File.WriteAllText(path, bytes.Replace(">80<", ">81<", StringComparison.Ordinal));
            var result = f.Service.Confirm(changedSource, true);
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Conflict, result.Outcome);
            Assert.AreEqual(WorkspaceRuleUpdateState.NoMutation, result.RuleUpdate?.State);
            File.WriteAllText(path, bytes);
        }
        var owner = f.Owners.Capture();
        using (var wrongOwner = f.Service.ReviewAuthoredUpdate(owner, baseline.Binding, f.Resolver()))
        {
            Assert.IsNotNull(wrongOwner.UpdatePreview);
            Assert.IsNotNull(wrongOwner.UpdatePreview.AmendOnly, wrongOwner.UpdatePreview.AmendOnlyUnavailableReason);
            f.Owners.Set(new OwnerScope("other-owner9976"));
            using var refused = f.Service.ReviewAuthoredUpdate(f.Owners.Capture(), baseline.Binding, f.Resolver());
            Assert.IsNull(refused.UpdatePreview);
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Unavailable, f.Service.Confirm(wrongOwner, true).Outcome);
            f.Owners.Set(OwnerScope.LocalSingleUser);
        }
        var clock = new ReviewClock();
        var timed = new WorkspacePrivateRuleSourceClosureRestoreService(f.Store, f.Owners, f.Queries, clock);
        using (var expired = timed.ReviewAuthoredUpdate(f.Owners.Capture(), baseline.Binding, f.Resolver()))
        {
            Assert.IsNotNull(expired.UpdatePreview);
            clock.Now += TimeSpan.FromHours(1);
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.ReviewExpired, timed.Confirm(expired, true).Outcome);
        }
        CollectionAssert.AreEqual(baseline.ExportPrivateBytes(), f.Export().ExportPrivateBytes());
        Assert.AreEqual(0, f.Service.ListUpdateAlternatives(f.Owners.Capture(), f.Id).Count);
        using var stale = f.Service.ReviewAuthoredUpdate(f.Owners.Capture(), baseline.Binding, f.Resolver());
        using var current = f.Service.ReviewAuthoredUpdate(f.Owners.Capture(), baseline.Binding, f.Resolver());
        Assert.IsNotNull(stale.UpdatePreview);
        Assert.IsNotNull(stale.UpdatePreview.AmendOnly, stale.UpdatePreview.AmendOnlyUnavailableReason);
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, f.Service.Confirm(current, true).Outcome);
        var accepted = f.Export();
        Assert.AreNotEqual(WorkspaceContinuationRestoreOutcome.Applied, f.Service.Confirm(stale, true).Outcome);
        using var staleBaseline = f.Service.ReviewAuthoredUpdate(f.Owners.Capture(), baseline.Binding, f.Resolver());
        Assert.IsNull(staleBaseline.UpdatePreview);
        CollectionAssert.AreEqual(accepted.ExportPrivateBytes(), f.Export().ExportPrivateBytes());
    }

    [TestMethod]
    public void AppliedAmend9976_Native_probe_failure_refuses_before_authoring_or_publication()
    {
        using var f = new SavedRunner(false);
        var baseline = f.Export();
        f.StageAmend();
        foreach (bool loader in new[] { false, true })
        {
            var store = f.CreateFaultingStore(new ProbeFailure(loader));
            var service = new WorkspacePrivateRuleSourceClosureRestoreService(store, f.Owners, f.Queries);
            using var review = service.ReviewAuthoredUpdate(f.Owners.Capture(), baseline.Binding, f.Resolver());
            Assert.IsNull(review.UpdatePreview);
            CollectionAssert.Contains(review.Result.Blockers!.ToArray(), "rule-update-durability-unavailable");
            Assert.AreEqual(0, service.ListUpdateAlternatives(f.Owners.Capture(), f.Id).Count);
            CollectionAssert.AreEqual(baseline.ExportPrivateBytes(), f.Export().ExportPrivateBytes());
        }
    }

    [TestMethod]
    public void AppliedAmend9976_Post_replace_flush_failure_is_unknown_and_recovered_without_replay()
    {
        using var f = new SavedRunner(false);
        var baseline = f.Export(); f.StageAmend();
        var store = f.CreateFaultingStore(new RecordFlushFailure());
        var service = new WorkspacePrivateRuleSourceClosureRestoreService(store, f.Owners, f.Queries);
        using var review = service.ReviewAuthoredUpdate(f.Owners.Capture(), baseline.Binding, f.Resolver());
        Assert.IsNotNull(review.UpdatePreview);
        var attempted = service.Confirm(review, true);
        Assert.AreNotEqual(WorkspaceContinuationRestoreOutcome.Applied, attempted.Outcome);
        Assert.AreEqual(WorkspaceRuleUpdateState.Unknown, attempted.RuleUpdate?.State);
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.ReviewConsumed, service.Confirm(review, true).Outcome);
        f.Reopen();
        var recovered = f.Service.Recover(f.Owners.Capture(), f.Id, review.OperationId, review.AdmissionDigest!);
        Assert.AreEqual(WorkspaceRuleUpdateState.CommittedUpdate, recovered.RuleUpdate?.State);
        Assert.AreEqual(80m, f.Quote());
        Assert.IsTrue(f.Service.ListUpdateAlternatives(f.Owners.Capture(), f.Id).Any(row => row.Binding == baseline.Binding));
    }

    private static void RequireOrdinaryWindows9981()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Native ordinary-user Windows test; not executed on this OS.");
            return;
        }
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        Assert.IsFalse(new System.Security.Principal.WindowsPrincipal(identity)
            .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator), "Run this acceptance WITHOUT elevation.");
    }

    [DataTestMethod]
    [DataRow(nameof(FileWorkspaceStoreFaultStage.BeforeWindowsRuleUpdateJournalPublished), false)]
    [DataRow(nameof(FileWorkspaceStoreFaultStage.AfterWindowsRuleUpdateJournalPublished), false)]
    [DataRow(nameof(FileWorkspaceStoreFaultStage.BeforeWindowsRuleUpdateCommitPublished), true)]
    [DataRow(nameof(FileWorkspaceStoreFaultStage.AfterWindowsRuleUpdateCommitPublished), true)]
    public void OrdinaryWindows9981_Publication_boundary_keeps_original_and_recovers_same_operation(
        string stageName, bool adopted)
    {
        RequireOrdinaryWindows9981();
        using var f = new SavedRunner(false);
        var original = f.Export();
        f.StageAmend();
        var fault = new StageFault9981(Enum.Parse<FileWorkspaceStoreFaultStage>(stageName));
        var store = f.CreateFaultingStore(fault);
        var service = new WorkspacePrivateRuleSourceClosureRestoreService(store, f.Owners, f.Queries);
        using var review = service.ReviewAuthoredUpdate(f.Owners.Capture(), original.Binding, f.Resolver());
        Assert.IsNotNull(review.UpdatePreview);
        var result = service.Confirm(review, true);
        Assert.IsTrue(fault.Hit);
        Assert.AreNotEqual(WorkspaceContinuationRestoreOutcome.Applied, result.Outcome);
        Assert.AreEqual(WorkspaceRuleUpdateState.Unknown, result.RuleUpdate?.State);
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.ReviewConsumed, service.Confirm(review, true).Outcome);
        f.Reopen();
        var recovered = f.Service.Recover(f.Owners.Capture(), f.Id, review.OperationId, review.AdmissionDigest!);
        Assert.AreEqual(adopted ? WorkspaceRuleUpdateState.CommittedUpdate : WorkspaceRuleUpdateState.Unknown, recovered.RuleUpdate?.State);
        Assert.AreEqual(adopted ? 80m : 10m, f.Quote());
        Assert.IsTrue(f.Service.ListUpdateAlternatives(f.Owners.Capture(), f.Id)
            .Any(value => value.Binding == original.Binding));
    }

    [TestMethod]
    public void OrdinaryWindows9981_Durable_journal_repairs_lost_rename_and_dependencies_without_new_history()
        => AssertDurableWindowsJournal9981(linkedOwner: false);

    [TestMethod]
    public void OrdinaryWindows9981_Linked_owner_durable_journal_repairs_without_new_history()
        => AssertDurableWindowsJournal9981(linkedOwner: true);

    private static void AssertDurableWindowsJournal9981(bool linkedOwner)
    {
        RequireOrdinaryWindows9981();
        using var f = new SavedRunner(false, authenticatedHistory: true,
            owner: linkedOwner ? new OwnerScope("install-account-v1:" + new string('a', 64)) : OwnerScope.LocalSingleUser);
        string path = Directory.GetFiles(f.State, f.Id.Value + ".json", SearchOption.AllDirectories).Single();
        byte[] before = File.ReadAllBytes(path);
        DateTime beforeTime = File.GetLastWriteTimeUtc(path);
        var original = f.Export();
        f.StageAmend();
        using var review = f.Service.ReviewAuthoredUpdate(f.Owners.Capture(), original.Binding, f.Resolver());
        Assert.IsNotNull(review.UpdatePreview);
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, f.Service.Confirm(review, true).Outcome);
        byte[] published = File.ReadAllBytes(path);
        DateTime publishedTime = File.GetLastWriteTimeUtc(path);
        var exported = f.Export().ExportPrivateBytes();
        // Model loss of the final ReplaceFile namespace update, NOT a power-cut test.
        File.WriteAllBytes(path, before);
        File.SetLastWriteTimeUtc(path, beforeTime);
        foreach (string capture in Directory.GetFiles(f.State, "*.bin", SearchOption.AllDirectories)) File.Delete(capture);
        Directory.Delete(f.Sources, true);
        f.Reopen();
        Assert.AreEqual(80m, f.Quote()); // ordinary read performs same-operation redo first
        CollectionAssert.AreEqual(published, File.ReadAllBytes(path));
        Assert.AreEqual(publishedTime, File.GetLastWriteTimeUtc(path));
        CollectionAssert.AreEqual(exported, f.Export().ExportPrivateBytes());
        Assert.AreEqual(WorkspaceRuleUpdateState.CommittedUpdate,
            f.Service.Recover(f.Owners.Capture(), f.Id, review.OperationId, review.AdmissionDigest!).RuleUpdate?.State);
        var saved = f.ReadCurrent();
        var beforeAlias = f.Export();
        var aliasReceipt = EditAlias10141(f.Store, f.Owners, f.Id, saved.ContentRevision, "Later Windows save 10141");
        var edited = f.ReadCurrent();
        AssertAliasChange10141(saved, edited, "Later Windows save 10141", aliasReceipt);
        var laterExport = f.Export();
        AssertAliasHistory10141(beforeAlias, laterExport, f.Queries);
        Assert.AreEqual(80m, f.Quote());
        byte[] later = File.ReadAllBytes(path);
        f.Reopen();
        var reopened = f.ReadCurrent();
        Assert.AreEqual(edited.ContentRevision, reopened.ContentRevision);
        Assert.AreEqual(reopened.ContentRevision, reopened.SavedRevision);
        Assert.AreEqual(edited.Document.Content, reopened.Document.Content);
        Assert.AreEqual(80m, f.Quote());
        Assert.AreEqual(WorkspaceRuleUpdateState.CommittedUpdate,
            f.Service.Recover(f.Owners.Capture(), f.Id, review.OperationId, review.AdmissionDigest!).RuleUpdate?.State);
        CollectionAssert.AreEqual(laterExport.ExportPrivateBytes(), f.Export().ExportPrivateBytes());
        CollectionAssert.AreEqual(later, File.ReadAllBytes(path)); // never rewind a later save
        using var old = f.Service.ReviewUpdateAlternative(f.Owners.Capture(), f.Id, review.OperationId, f.Resolver());
        Assert.IsNotNull(old.UpdatePreview);
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, f.Service.Confirm(old, true).Outcome);
        f.Reopen();
        Assert.AreEqual(10m, f.Quote());
    }

    [TestMethod]
    public void OrdinaryWindows9981_Recovery_failure_missing_target_and_changed_slot_never_recreate()
    {
        RequireOrdinaryWindows9981();
        using var f = new SavedRunner(false);
        string path = Directory.GetFiles(f.State, f.Id.Value + ".json", SearchOption.AllDirectories).Single();
        byte[] before = File.ReadAllBytes(path);
        DateTime beforeTime = File.GetLastWriteTimeUtc(path);
        var original = f.Export();
        f.StageAmend();
        using var review = f.Service.ReviewAuthoredUpdate(f.Owners.Capture(), original.Binding, f.Resolver());
        Assert.IsNotNull(review.UpdatePreview);
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, f.Service.Confirm(review, true).Outcome);
        byte[] published = File.ReadAllBytes(path);
        DateTime publishedTime = File.GetLastWriteTimeUtc(path);
        byte[] publishedExport = f.Export().ExportPrivateBytes();
        File.WriteAllBytes(path, before);
        File.SetLastWriteTimeUtc(path, beforeTime);
        byte[]? slot = File.Exists(path + ".slot") ? File.ReadAllBytes(path + ".slot") : null;
        string temporaryPattern = Path.GetFileName(path) + ".tmp.*";
        var recoveryTemporaries = new List<string>();
        var fault = new StageFault9981(FileWorkspaceStoreFaultStage.BeforeWindowsRuleUpdateRecoveryReplace,
            (_, temporary) => recoveryTemporaries.Add(temporary));
        var store = f.CreateFaultingStore(fault);
        Assert.AreEqual(0, Directory.GetFiles(Path.GetDirectoryName(path)!, temporaryPattern).Length);
        for (int attempt = 0; attempt < 3; attempt++)
        {
            Assert.IsFalse(store.Get(f.Id).Success);
            Assert.IsTrue(fault.Hit);
            Assert.AreEqual(attempt + 1, recoveryTemporaries.Count);
            Assert.IsFalse(File.Exists(recoveryTemporaries[attempt]));
            Assert.AreEqual(0, Directory.GetFiles(Path.GetDirectoryName(path)!, temporaryPattern).Length);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
            Assert.AreEqual(beforeTime, File.GetLastWriteTimeUtc(path));
            Assert.AreEqual(slot is not null, File.Exists(path + ".slot"));
            if (slot is not null) CollectionAssert.AreEqual(slot, File.ReadAllBytes(path + ".slot"));
        }
        File.WriteAllText(path + ".slot", Guid.NewGuid().ToString("N"));
        f.Reopen();
        Assert.IsFalse(f.Store.Get(f.Id).Success);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
        Assert.AreEqual(beforeTime, File.GetLastWriteTimeUtc(path));
        Assert.AreEqual(0, Directory.GetFiles(Path.GetDirectoryName(path)!, temporaryPattern).Length);
        if (slot is null) File.Delete(path + ".slot"); else File.WriteAllBytes(path + ".slot", slot);
        f.Reopen();
        Assert.IsNotNull(f.ReadCurrent());
        CollectionAssert.AreEqual(published, File.ReadAllBytes(path));
        Assert.AreEqual(publishedTime, File.GetLastWriteTimeUtc(path));
        CollectionAssert.AreEqual(publishedExport, f.Export().ExportPrivateBytes());
        Assert.AreEqual(WorkspaceRuleUpdateState.CommittedUpdate,
            f.Service.Recover(f.Owners.Capture(), f.Id, review.OperationId, review.AdmissionDigest!).RuleUpdate?.State);
        Assert.AreEqual(0, Directory.GetFiles(Path.GetDirectoryName(path)!, temporaryPattern).Length);
        File.Delete(path);
        f.Reopen();
        Assert.IsFalse(f.Store.Get(f.Id).Success);
        Assert.IsFalse(File.Exists(path));
        Assert.AreEqual(WorkspaceRuleUpdateState.Unknown,
            f.Service.Recover(f.Owners.Capture(), f.Id, review.OperationId, review.AdmissionDigest!).RuleUpdate?.State);
    }

    [TestMethod]
    public void OrdinaryWindows9981_Final_target_deletion_and_ancestor_substitution_are_refused()
    {
        RequireOrdinaryWindows9981();
        using var f = new SavedRunner(false);
        var original = f.Export();
        f.StageAmend();
        bool namespaceRefused = false;
        string? removed = null;
        var fault = new StageFault9981(FileWorkspaceStoreFaultStage.AfterWindowsRuleUpdateJournalPublished, (path, _) =>
        {
            string directory = Path.GetDirectoryName(path)!;
            try { Directory.Move(directory, directory + ".moved9981"); }
            catch (IOException) { namespaceRefused = true; }
            Assert.IsTrue(namespaceRefused, "Ancestor must remain pinned across publication.");
            File.Delete(path);
            removed = path;
        }, throwAfter: false);
        var store = f.CreateFaultingStore(fault);
        var service = new WorkspacePrivateRuleSourceClosureRestoreService(store, f.Owners, f.Queries);
        using var review = service.ReviewAuthoredUpdate(f.Owners.Capture(), original.Binding, f.Resolver());
        Assert.IsNotNull(review.UpdatePreview);
        Assert.AreNotEqual(WorkspaceContinuationRestoreOutcome.Applied, service.Confirm(review, true).Outcome);
        Assert.IsTrue(fault.Hit);
        Assert.IsNotNull(removed);
        Assert.IsFalse(File.Exists(removed));
        Assert.AreEqual(WorkspaceRuleUpdateState.Unknown,
            service.Recover(f.Owners.Capture(), f.Id, review.OperationId, review.AdmissionDigest!).RuleUpdate?.State);
        Assert.IsFalse(File.Exists(removed));
    }

    [TestMethod]
    public void OrdinaryWindows9981_Journal_reparse_and_tampered_commit_are_refused()
    {
        RequireOrdinaryWindows9981();
        using var f = new SavedRunner(false);
        var original = f.Export();
        f.StageAmend();
        using var review = f.Service.ReviewAuthoredUpdate(f.Owners.Capture(), original.Binding, f.Resolver());
        Assert.IsNotNull(review.UpdatePreview);
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, f.Service.Confirm(review, true).Outcome);
        string ready = Directory.GetFiles(f.State, review.OperationId.ToString("N") + ".ready", SearchOption.AllDirectories).Single();
        string commit = Path.ChangeExtension(ready, ".commit");
        byte[] marker = File.ReadAllBytes(commit);
        File.WriteAllText(commit, new string('0', 64));
        f.Reopen();
        Assert.IsFalse(f.Store.Get(f.Id).Success);
        File.WriteAllBytes(commit, marker);
        string outside = Path.Combine(f.State, "ready-outside9981");
        File.Move(ready, outside);
        try { File.CreateSymbolicLink(ready, outside); }
        catch (Exception error) when (error is UnauthorizedAccessException || error is IOException && (error.HResult & 0xffff) == 1314)
        {
            File.Move(outside, ready);
            Assert.Inconclusive("Tampered marker refusal exercised; this ordinary token cannot create a test symlink. Native reparse acceptance remains unexecuted.");
        }
        try
        {
            f.Reopen();
            Assert.IsFalse(f.Store.Get(f.Id).Success);
        }
        finally { File.Delete(ready); File.Move(outside, ready); }
    }

    private sealed class StageFault9981(FileWorkspaceStoreFaultStage selected,
        Action<string, string>? callback = null, bool throwAfter = true) : IFileWorkspaceStoreFaultInjector
    {
        internal bool Hit { get; private set; }
        public void OnStage(FileWorkspaceStoreFaultStage stage, string targetPath, string tempPath)
        {
            if (stage != selected) return;
            Hit = true;
            callback?.Invoke(targetPath, tempPath);
            if (throwAfter) throw new IOException("test-only Windows journal boundary failure");
        }
    }

    private sealed class RecordFlushFailure : IFileWorkspaceStoreFaultInjector
    {
        public void OnStage(FileWorkspaceStoreFaultStage stage, string targetPath, string tempPath)
        {
            if (stage == FileWorkspaceStoreFaultStage.BeforeRuleUpdateRecordDirectorySync)
                throw new IOException("test-only post-publication flush fault");
        }
    }

    private sealed class ProbeFailure(bool loader) : IFileWorkspaceStoreFaultInjector
    {
        public void OnStage(FileWorkspaceStoreFaultStage stage, string targetPath, string tempPath)
        {
            if (stage == FileWorkspaceStoreFaultStage.BeforeRuleUpdateNativeProbe)
            {
                if (loader) throw new EntryPointNotFoundException("test-only native loader fault");
                throw new IOException("test-only required flush fault");
            }
        }
    }
    private sealed class ReviewClock : TimeProvider
    {
        internal DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static void CheckTransport(WorkspacePrivateRuleSourceClosure closure)
    {
        byte[] bytes = closure.ExportPrivateBytes();
        var verifier = new WorkspaceRuleEnvironmentTransportVerifier();
        // Deliberately split lengths/tokens; checkpoint through actual JSON state.
        for (int i = 0; i < bytes.Length; i += 16383)
        {
            verifier.Append(bytes.AsSpan(i, Math.Min(16383, bytes.Length - i)));
            verifier = JsonSerializer.Deserialize<WorkspaceRuleEnvironmentTransportVerifier>(JsonSerializer.Serialize(verifier))!;
        }
        verifier.Complete(new(WorkspaceRuleEnvironmentTransfer.SchemaV1, closure.Binding, bytes.Length));
    }
    private static void CheckHistoryFramingRefusals(WorkspacePrivateRuleSourceClosure closure, ICharacterFileQueries queries)
    {
        byte[] bytes = closure.ExportPrivateBytes();
        using var stream = new MemoryStream(bytes);
        using var reader = new BinaryReader(stream);
        void SkipBlock() { int length = reader.ReadInt32(); stream.Position += length; }
        SkipBlock(); SkipBlock(); int archives = reader.ReadInt32();
        for (int i = 0; i < archives; i++) { SkipBlock(); SkipBlock(); }
        SkipBlock(); SkipBlock(); int historyOffset = checked((int)stream.Position);
        // The history-free V2 prefix is still supported with its own exact digest.
        byte[] prefix = bytes[..historyOffset];
        var prefixBinding = closure.Binding with { ClosureDigest = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(prefix)) };
        var plain = new WorkspaceRuleEnvironmentTransportVerifier(); plain.Append(prefix);
        plain.Complete(new(WorkspaceRuleEnvironmentTransfer.SchemaV1, prefixBinding, prefix.Length));
        // Custody observes framing/digest, never claims canonical/signature admission.
        // Core rejects even semantically identical history with noncanonical bytes.
        int historyLength = BitConverter.ToInt32(bytes, historyOffset);
        byte[] noncanonical = [.. prefix, .. BitConverter.GetBytes(historyLength + 1), (byte)' ', .. bytes[(historyOffset + 4)..]];
        var noncanonicalBinding = closure.Binding with
        { ClosureDigest = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(noncanonical)) };
        var custody = new WorkspaceRuleEnvironmentTransportVerifier(); custody.Append(noncanonical);
        custody.Complete(new(WorkspaceRuleEnvironmentTransfer.SchemaV1, noncanonicalBinding, noncanonical.Length));
        Assert.ThrowsExactly<InvalidOperationException>(() => WorkspacePrivateRuleSourceClosure.Import(noncanonical,
            noncanonicalBinding, WorkspacePrivateRuleSourceClosureBinding.MaximumBytes, queries));
        foreach (byte[] bad in new byte[][] { bytes[..^1], [.. bytes, (byte)0], [.. prefix, (byte)1],
            [.. prefix, .. BitConverter.GetBytes(WorkspaceAuthenticatedHistory.MaximumBytes + 1)] })
        {
            Assert.ThrowsExactly<InvalidDataException>(() =>
            {
                var v = new WorkspaceRuleEnvironmentTransportVerifier(); v.Append(bad);
                var binding = closure.Binding with { ClosureDigest = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bad)) };
                v.Complete(new(WorkspaceRuleEnvironmentTransfer.SchemaV1, binding, bad.Length));
            });
        }
    }

    // The mundane Priority path from ReadyContext uses A/B/C/D/E once each and
    // real creation-authority, draft and finalization services. Keep this path here:
    // ReadyContext belongs to the separate Racial test project, not this assembly.
    // Import the whole finalized .chum5 payload, never relabel Soma's allocations
    // or transplant native creation receipts to a different workspace id.
    internal static string CreatePriorityImport10101(string sources)
        => CreatePriorityImport10101(sources, fundAthletics: false, includeExplicitMember: false);

    private static string CreatePriorityImport10101(string sources, bool fundAthletics, bool includeExplicitMember,
        bool verifyFinalizationBoundary = false)
    {
        string directory = Path.Combine(Path.GetTempPath(), "chummer-priority-import10101-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var resolver = new FileSystemCharacterSourceDataResolver(new FileSystemContentOverlayCatalogService(sources, sources, null));
            var queries = new XmlCharacterFileQueries(new CharacterFileService());
            var store = new FileWorkspaceStore(directory);
            // ReadyContext.BootstrapPersistedShapeFixture is the established
            // selected-custom-source entry. Bind the pre-decision shape before
            // any draft exists; ordinary empty-profile bootstrap has no pack selection.
            var character = XElement.Parse($"""
                <character>
                  <name>Priority Runner</name><alias>Priority10101</alias><buildmethod>Priority</buildmethod>
                  <createdversion>5.225.0</createdversion><appversion>5.225.0</appversion>
                  <karma>0</karma><nuyen>0</nuyen><created>False</created><gameedition>SR5</gameedition>
                  <settings>{CharacterCreationBootstrapProfiles.PrioritySettingsProfileId}</settings>
                  <{CharacterCreationBootstrapXml.MarkerElement}>
                    <{CharacterCreationBootstrapXml.SchemaElement}>{CharacterCreationBootstrapSchemas.MarkerV1}</{CharacterCreationBootstrapXml.SchemaElement}>
                    <{CharacterCreationBootstrapXml.StageElement}>{CharacterCreationBootstrapStages.AwaitingFoundationSelection}</{CharacterCreationBootstrapXml.StageElement}>
                  </{CharacterCreationBootstrapXml.MarkerElement}>
                  <streetcred>0</streetcred><notoriety>0</notoriety><publicawareness>0</publicawareness><burntstreetcred>0</burntstreetcred>
                  <expenses /><improvements /><contacts />
                  <customdatadirectorynames><directoryname>Seed9967</directoryname><directoryname>First</directoryname><directoryname>Second</directoryname></customdatadirectorynames>
                </character>
                """);
            var id = new CharacterWorkspaceId(Guid.NewGuid().ToString("N"));
            var document = new WorkspaceDocument(new WorkspacePayloadEnvelope("sr5", 1,
                "sr5/chum5-xml", character.ToString(SaveOptions.DisableFormatting)));
            Assert.IsTrue(CharacterCreationBootstrapAuthority.TryPrepareBinding(id, document, resolver,
                out var binding, out _, out var blockers), string.Join(",", blockers));
            document = document with { State = document.State with
            { AuxiliaryState = new WorkspaceDocumentAuxiliaryState(CharacterCreationBootstrapBinding: binding) } };
            var created = ((ICharacterCreationBootstrapAtomicCreateCapability)store)
                .CreateCharacterCreationBootstrapWorkspaceDocument(id, document);
            Assert.IsTrue(created.Success, created.Error);
            var prerequisites = new CharacterCreationPrerequisiteService(store, queries, resolver);
            var prerequisite = prerequisites.Load(new(id)).Value!;
            var ranks = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [CharacterCreationPriorityCategoryIds.Heritage] = "A",
                [CharacterCreationPriorityCategoryIds.Attributes] = "B",
                [CharacterCreationPriorityCategoryIds.Skills] = "C",
                [CharacterCreationPriorityCategoryIds.Resources] = "D",
                [CharacterCreationPriorityCategoryIds.Talent] = "E"
            };
            var heritage = prerequisite.Authority.Options.Single(x => x.CategoryId == CharacterCreationPriorityCategoryIds.Heritage && x.Rank == "A")
                .HeritageOptions.First(x => x.IsEnabled && x.MetavariantSourceId is null && x.MetatypeName == "Human");
            var talent = prerequisite.Authority.Options.Single(x => x.CategoryId == CharacterCreationPriorityCategoryIds.Talent && x.Rank == "E")
                .TalentOptions.First(x => x.IsEnabled && string.Equals(x.Value, CharacterCreationMagicResonanceKinds.Mundane, StringComparison.OrdinalIgnoreCase)
                    && x.Magic is null && x.Resonance is null && x.Depth is null && x.ActiveSkillGrant is null && x.SkillGroupGrant is null);
            var foundation = prerequisites.Preview(new(prerequisite.Binding, ranks)
            { HeritageSelectionId = heritage.SelectionId, TalentSelectionId = talent.SelectionId }).Value!;
            Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, prerequisites.Confirm(new(foundation.Binding,
                ranks, foundation.PreviewDigest, true) { HeritageSelectionId = heritage.SelectionId, TalentSelectionId = talent.SelectionId }).Outcome);
            var attributes = new CharacterCreationAttributesService(store, resolver);
            var attributePreview = attributes.Preview(new(attributes.Load(new(id)).Value!.Binding, [])).Value!;
            Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, attributes.Confirm(new(attributePreview.Binding,
                [], attributePreview.PreviewDigest, true)).Outcome);
            var skills = new CharacterCreationSkillsService(store, resolver);
            var skillState = skills.Load(new(id)).Value!;
            var native = skillState.Authority.KnowledgeSkills.First(x => x.CanBeNativeLanguage);
            CharacterCreationSkillAllocation[] allocations = [new(native.SourceSkillId, CharacterCreationSkillKinds.Knowledge, null, null, true)];
            var athletics = fundAthletics ? skillState.Authority.SkillGroups.Single(group => group.Name == "Athletics") : null;
            // This human can run and swim but cannot fly. Exercise all three
            // applicable Athletics members without granting the fourth.
            string[] memberIds = athletics is null ? [] : new[] { "Gymnastics", "Running", "Swimming" }
                .Select(name => skillState.Authority.ActiveSkills.Single(skill => skill.Name == name).SourceSkillId)
                .ToArray();
            string? flightId = athletics is null ? null : skillState.Authority.ActiveSkills
                .Single(skill => skill.Name == "Flight").SourceSkillId;
            if (athletics is not null)
                CollectionAssert.AreEquivalent(memberIds.Append(flightId!).ToArray(), athletics.MemberSkillSourceIds.ToArray());
            CharacterCreationSkillGroupAllocation[] groups = athletics is null ? [] : [new(athletics.GroupId, 1)];
            var personal = includeExplicitMember ? skillState.Authority.ActiveSkills.Single(skill => skill.Name == "Pistols") : null;
            if (includeExplicitMember)
                allocations = [.. allocations,
                    new(memberIds[0], CharacterCreationSkillKinds.Active, 1, null, false),
                    new(personal!.SourceSkillId, CharacterCreationSkillKinds.Active, 2, null, false)];
            var skillPreview = skills.Preview(new(skillState.Binding, allocations, groups)).Value!;
            Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, skills.Confirm(new(skillPreview.Binding,
                allocations, groups, skillPreview.PreviewDigest, "skills-import10101", true)).Outcome);
            var savedSkills = store.Get(id).Value!.Document.AuxiliaryState.CharacterCreationSkillsDraft!;
            if (fundAthletics)
            {
                Assert.AreEqual(includeExplicitMember ? 2 : 0, savedSkills.ActivePointUsed);
                Assert.AreEqual(1, savedSkills.SkillGroupPointUsed);
                Assert.AreEqual(0, savedSkills.KnowledgePointUsed);
                Assert.AreEqual(allocations.Length, savedSkills.Skills.Count, "The saved draft must remain sparse.");
                Assert.AreEqual(allocations.Length, savedSkills.Allocations.Count);
            }
            string savedSkillsJson = JsonSerializer.Serialize(savedSkills);
            var qualities = new CharacterCreationQualitiesService(store, resolver, prerequisites, attributes);
            var qualityPreview = qualities.Preview(new(qualities.Load(new(id)).Value!.Binding, [])).Value!;
            Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, qualities.Confirm(new(qualityPreview.Binding,
                [], qualityPreview.PreviewDigest, "qualities-import10101", Guid.NewGuid(), true)).Outcome);
            var resources = new CharacterCreationResourcesService(store, resolver);
            var resourceState = resources.Load(new(id)).Value!;
            var zeroKarma = resourceState.Options.Single(x => x.IsEnabled && x.KarmaInvestment == 0);
            var resourcePreview = resources.Preview(new(resourceState.Binding, zeroKarma.OptionId)).Value!;
            Assert.AreEqual(CharacterCreationResourcesOutcomes.Applied, resources.Confirm(new(resourcePreview.Binding,
                zeroKarma.OptionId, resourcePreview.PreviewDigest, "resources-import10101", true)).Outcome);
            var gear = new CharacterCreationGearService(store, resolver);
            var gearPreview = gear.Preview(new(gear.Load(new(id)).Value!.Binding, [])).Value!;
            Assert.AreEqual(CharacterCreationGearOutcomes.Applied, gear.Confirm(new(gearPreview.Binding,
                [], gearPreview.PreviewDigest, "gear-import10101", true)).Outcome);
            var finalizer = new CharacterCreationFinalizationService(store, queries, prerequisites, attributes, skills, qualities,
                new CharacterCreationMagicResonanceService(store, resolver), resources, gear, resolver);
            var state = finalizer.Load(new(id)).Value!;
            Assert.IsTrue(state.CanReview, string.Join(",", state.Blockers));
            Assert.IsTrue(state.Steps.All(step => step.IsComplete));
            Assert.AreEqual(CharacterCreationBuildMethods.Priority, state.Binding.BuildMethod);
            var source = resolver.TryCreateContext(store.Get(id).Value!.Document.Content);
            Assert.IsNotNull(source);
            Assert.IsTrue(source!.TryResolveCreationDefaultStartingNuyen(out var cash));
            Assert.IsNotNull(cash);
            var reviewed = finalizer.Review(new(state.Binding) { StartingCash = new(cash!.AuthorityDigest, cash.Dice) });
            Assert.IsNotNull(reviewed.Value, string.Join(",", reviewed.Blockers));
            var review = reviewed.Value!;
            Assert.IsTrue(review.CanConfirm, string.Join(",", review.Blockers));
            Assert.IsNotNull(review.Plan);
            if (fundAthletics)
            {
                Assert.IsFalse(review.Plan!.OrderedDeltas.Any(row =>
                    row.DeltaId == $"skill:{CharacterCreationSkillKinds.Active}:{flightId}"));
                foreach (string sourceId in memberIds)
                {
                    var member = skillState.Authority.ActiveSkills.Single(skill => skill.SourceSkillId == sourceId);
                    var delta = review.Plan!.OrderedDeltas.Single(row => row.DeltaId == $"skill:{CharacterCreationSkillKinds.Active}:{sourceId}");
                    Assert.AreEqual(sourceId, delta.TargetId);
                    Assert.AreEqual(member.Name, delta.TargetName);
                }
                var repeated = finalizer.Review(new(state.Binding) { StartingCash = review.Plan!.StartingCash });
                Assert.AreEqual(review.Plan.PlanDigest, repeated.Value?.Plan?.PlanDigest,
                    "Expanded member identities and audit deltas must be deterministic.");
                Assert.AreEqual(savedSkillsJson, JsonSerializer.Serialize(
                    store.Get(id).Value!.Document.AuxiliaryState.CharacterCreationSkillsDraft));
            }
            var beforeFinalization = store.Get(id).Value!;
            var finalSkillsState = fundAthletics ? skills.Load(new(id)).Value : null;
            var command = new CharacterCreationFinalizationConfirmRequest(state.Binding, review.PreviewDigest,
                review.Plan!.PlanDigest, "priority-import10101", true) { StartingCash = review.Plan.StartingCash };
            if (verifyFinalizationBoundary)
                AssertSparseGroupGenericFinalizationRejected(directory, store, beforeFinalization, finalizer, command);
            var applied = finalizer.Confirm(command);
            Assert.AreEqual(CharacterCreationFinalizationOutcomes.Applied, applied.Outcome, string.Join(",", applied.Blockers));
            if (fundAthletics)
            {
                var finalized = store.Get(id).Value!;
                Assert.AreEqual(savedSkillsJson, JsonSerializer.Serialize(finalized.Document.AuxiliaryState
                    .CharacterCreationFinalizationArchive!.State.CharacterCreationSkillsDraft));
                Assert.IsTrue(CharacterCreationFinalizationReceiptLedgerIntegrity.IsValidTransition(id,
                    beforeFinalization.ContentRevision, beforeFinalization.SavedRevision, finalized.ContentRevision,
                    beforeFinalization.Document, finalized.Document, finalSkillsState),
                    "Receipt replay must verify the expanded output against the validated skill authority.");
            }
            string xml = store.Get(id).Value!.Document.Content;
            character = XElement.Parse(xml);
            Assert.AreEqual("True", character.Element("created")!.Value);
            Assert.AreEqual(CharacterCreationBuildMethods.Priority, character.Element("buildmethod")!.Value);
            Assert.AreEqual(CharacterCreationBootstrapProfiles.PrioritySettingsProfileId, character.Element("settings")!.Value);
            CollectionAssert.AreEqual(new[] { "Seed9967", "First", "Second" },
                character.Element("customdatadirectorynames")!.Elements("directoryname").Select(x => x.Value).ToArray());
            if (athletics is not null)
            {
                var newSkills = character.Element("newskills")!;
                var active = newSkills.Element("skills")!.Elements("skill").ToArray();
                Assert.AreEqual(memberIds.Length + (includeExplicitMember ? 1 : 0), active.Length);
                Assert.IsFalse(active.Any(row => Guid.Parse(row.Element("suid")!.Value) == Guid.Parse(flightId!)));
                Assert.AreEqual(active.Length, active.Select(row => row.Element("suid")!.Value).Distinct().Count());
                Assert.AreEqual(active.Length, active.Select(row => row.Element("guid")!.Value).Distinct().Count());
                foreach (string sourceId in memberIds)
                {
                    var member = active.Single(row => Guid.Parse(row.Element("suid")!.Value) == Guid.Parse(sourceId));
                    Assert.AreNotEqual(Guid.Empty, Guid.Parse(member.Element("guid")!.Value));
                    Assert.AreEqual("0", member.Element("base")!.Value, "The group supplies this rank exactly once.");
                    Assert.AreEqual("0", member.Element("karma")!.Value);
                }
                if (personal is not null)
                    Assert.AreEqual("2", active.Single(row => Guid.Parse(row.Element("suid")!.Value)
                        == Guid.Parse(personal.SourceSkillId)).Element("base")!.Value);
                var group = newSkills.Element("groups")!.Elements("group").Single();
                Assert.AreEqual("Athletics", group.Element("name")!.Value);
                Assert.AreEqual("1", group.Element("base")!.Value);
                Assert.AreEqual("0", group.Element("karma")!.Value);
                Assert.AreEqual("True", newSkills.Element("knoskills")!.Elements("skill").Single()
                    .Element("isnativelanguage")!.Value);
            }
            if (verifyFinalizationBoundary)
            {
                var checkpoint = store.SaveCheckpoint(id, store.Get(id).Value!.ContentRevision);
                Assert.IsTrue(checkpoint.Success, checkpoint.Error);
                AssertNativeGroupFinalizationReopen(directory, sources, store.Get(id).Value!, command, resolver, queries);
            }
            return xml;
        }
        finally { Directory.Delete(directory, true); }
    }

    private static void AssertSparseGroupGenericFinalizationRejected(string directory, FileWorkspaceStore store,
        WorkspaceStoredDocument before, CharacterCreationFinalizationService finalizer,
        CharacterCreationFinalizationConfirmRequest command)
    {
        Assert.IsTrue(CharacterCreationSkillsService.NeedsGroupProjection(
            before.Document.AuxiliaryState.CharacterCreationSkillsDraft));
        var prepared = finalizer.PrepareCommit(command, out var expanded);
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Available, prepared.Outcome,
            string.Join(",", prepared.Blockers));
        Assert.IsNotNull(expanded);
        var archive = expanded!.AuxiliaryState.CharacterCreationFinalizationArchive!;
        var receipt = prepared.Value!;
        // Reconstruct the historical sparse projection using the actual saved
        // choices and cash. No missing member authority is invented for history.
        Assert.IsTrue(CharacterCreationFinalizationProjector.TryProject(before, out string sparseXml,
            out var deltas, out var anchors, out decimal karma, out decimal startingNuyen,
            out decimal remainingNuyen, out var blockers, receipt.CarryoverPolicy, archive.StartingCash),
            string.Join(",", blockers));
        Assert.AreNotEqual(expanded.Content, sparseXml);
        var plan = new CharacterCreationFinalizationPlan(CharacterCreationFinalizationSchemas.PlanV1,
            command.Binding, deltas, karma, startingNuyen, remainingNuyen, anchors,
            CharacterCreationFinalizationProjector.ComputeRawCharacterXmlDigest(sparseXml), string.Empty)
        {
            CarryoverPolicy = receipt.CarryoverPolicy,
            StartingCash = receipt.StartingCash,
            StartingCashAuthorityDigest = receipt.StartingCashAuthorityDigest
        };
        plan = plan with { PlanDigest = CharacterCreationFinalizationDigest.Compute(plan) };
        var review = new CharacterCreationFinalizationReview(CharacterCreationFinalizationSchemas.ReviewV1,
            command.Binding, plan, deltas, [], anchors, RequiresExplicitConfirmation: true,
            CanConfirm: true, PreviewDigest: string.Empty);
        review = review with { PreviewDigest = CharacterCreationFinalizationDigest.Compute(review) };
        var historicalCommand = command with
        {
            PlanDigest = plan.PlanDigest,
            PreviewDigest = review.PreviewDigest,
            IdempotencyKey = "historical-sparse-group"
        };
        string idempotencyDigest = CharacterCreationFinalizationDigest.ComputeIdempotencyKeyDigest(historicalCommand.IdempotencyKey);
        string commandDigest = CharacterCreationFinalizationService.ComputeCommandDigest(historicalCommand);
        receipt = receipt with
        {
            ReceiptId = CharacterCreationFinalizationDigest.Compute(new
            {
                Schema = CharacterCreationFinalizationSchemas.ReceiptV1,
                before.Id,
                idempotencyDigest,
                commandDigest
            }),
            IdempotencyKeyDigest = idempotencyDigest,
            CommandDigest = commandDigest,
            PlanDigest = plan.PlanDigest,
            PreviewDigest = review.PreviewDigest,
            RawCharacterXmlDigest = plan.ExpectedResultRawCharacterXmlDigest,
            ReceiptDigest = string.Empty
        };
        receipt = receipt with { ReceiptDigest = CharacterCreationFinalizationDigest.ComputeReceiptDigest(receipt) };
        var sparse = expanded with { State = expanded.State with
        {
            Payload = sparseXml,
            AuxiliaryState = CharacterCreationFinalizationReceiptLedgerIntegrity.ConsumeDrafts(
                before.Document.AuxiliaryState, [new(idempotencyDigest, commandDigest, receipt)], archive.StartingCash)
        } };
        Assert.IsTrue(WorkspaceAuxiliaryStateIntegrity.IsValidShape(before.Id,
            receipt.ContentRevision, sparse.AuxiliaryState));
        Assert.IsTrue(CharacterCreationFinalizationReceiptLedgerIntegrity.IsValidArchive(before.Id,
            receipt.ContentRevision, sparse.AuxiliaryState.CharacterCreationFinalizationArchive!,
            sparse.AuxiliaryState.CharacterCreationFinalizationReceipts));
        var historical = new WorkspaceStoredDocument(before.Id, sparse, receipt.ContentRevision,
            receipt.SavedRevision, DateTimeOffset.UnixEpoch);
        Assert.IsTrue(CharacterCreationFinalizationReceiptLedgerIntegrity.TryReadReceiptHistory(historical,
            out var history, out long historyRevision));
        Assert.AreEqual(before.ContentRevision, historyRevision);
        Assert.AreEqual(JsonSerializer.Serialize(before.Document.AuxiliaryState), JsonSerializer.Serialize(history));

        Assert.IsFalse(CharacterCreationFinalizationReceiptLedgerIntegrity.IsValidTransition(before.Id,
            before.ContentRevision, before.SavedRevision, receipt.ContentRevision, before.Document, sparse),
            "Historical sparse projection cannot authorize a newly submitted paid-group finalization.");
        string path = Directory.GetFiles(directory, before.Id.Value + ".json", SearchOption.AllDirectories).Single();
        byte[] bytes = File.ReadAllBytes(path);
        DateTime writeTime = File.GetLastWriteTimeUtc(path);
        var rejected = ((IWorkspaceAuxiliaryStateAtomicCommitCapability)store)
            .ReplaceWorkspaceDocumentAndAuxiliaryStateAndCheckpoint(before.Id, before.ContentRevision,
                before.Document.AuxiliaryStateDigest, sparse);
        Assert.IsFalse(rejected.Success, "The generic store must require live paid-group authority.");
        var unchanged = store.Get(before.Id).Value!;
        Assert.AreEqual(before.ContentRevision, unchanged.ContentRevision);
        Assert.AreEqual(before.SavedRevision, unchanged.SavedRevision);
        Assert.AreEqual(before.Document.Content, unchanged.Document.Content);
        Assert.AreEqual(JsonSerializer.Serialize(before.Document.AuxiliaryState),
            JsonSerializer.Serialize(unchanged.Document.AuxiliaryState));
        CollectionAssert.AreEqual(bytes, File.ReadAllBytes(path));
        Assert.AreEqual(writeTime, File.GetLastWriteTimeUtc(path));
    }

    private static void AssertNativeGroupFinalizationReopen(string directory, string sources,
        WorkspaceStoredDocument finalized, CharacterCreationFinalizationConfirmRequest command,
        ICharacterSourceDataResolver resolver, XmlCharacterFileQueries queries)
    {
        string path = Directory.GetFiles(directory, finalized.Id.Value + ".json", SearchOption.AllDirectories).Single();
        byte[] bytes = File.ReadAllBytes(path);
        DateTime writeTime = File.GetLastWriteTimeUtc(path);
        var freshStore = new FileWorkspaceStore(directory);
        var read = freshStore.Get(finalized.Id);
        Assert.IsTrue(read.Success, read.Error);
        AssertFinalizedGroupUnchanged(finalized, read.Value!);
        var replay = freshStore.CommitFinalization(OwnerScope.LocalSingleUser, command, resolver, queries);
        Assert.AreEqual(CharacterCreationFinalizationOutcomes.Replayed, replay.Outcome,
            string.Join(",", replay.Blockers));
        Assert.AreEqual(JsonSerializer.Serialize(finalized.Document.AuxiliaryState.CharacterCreationFinalizationReceipts![0].Receipt),
            JsonSerializer.Serialize(replay.Value));
        CollectionAssert.AreEqual(bytes, File.ReadAllBytes(path));
        Assert.AreEqual(writeTime, File.GetLastWriteTimeUtc(path));

        var owners = new Owners9976();
        var stamp = owners.Capture();
        var originalTarget = freshStore.ReadContinuationStorageTarget(stamp.Owner, finalized.Id);
        Assert.IsTrue(originalTarget.Success, originalTarget.Error);
        Assert.AreEqual(WorkspaceOperationOutcome.Success, originalTarget.Outcome);
        var predecessor = originalTarget.Value!;
        Assert.IsTrue(predecessor.Exists);
        Assert.AreEqual(stamp.Owner.NormalizedValue, predecessor.OwnerId);
        Assert.AreEqual(finalized.Id, predecessor.WorkspaceId);
        Assert.AreEqual(finalized.ContentRevision, predecessor.ContentRevision);
        Assert.AreEqual(predecessor.ContentRevision, predecessor.SavedRevision);
        Assert.IsTrue(Guid.TryParseExact(predecessor.IncarnationId, "N", out var incarnation) && incarnation != Guid.Empty);
        Assert.IsTrue(Guid.TryParseExact(predecessor.SlotGeneration, "N", out var slot) && slot != Guid.Empty);
        var baseline = new WorkspaceContinuationExportService(freshStore, owners).Export(stamp, finalized.Id);
        Assert.IsTrue(baseline.Success, baseline.Error);
        Assert.AreEqual(baseline.Value!.SnapshotDigest, predecessor.SnapshotDigest);
        string trust = Path.Combine(directory, ".workspace-origin-custody");
        var retainedStore = FileWorkspaceStore.CreateWithRetainedRuleSources(directory, queries,
            new FileWorkspaceStore.OriginTrustDomain(trust));
        Assert.IsFalse(new WorkspaceContinuationExportService(retainedStore, owners)
            .IsLocalCaptureSuccessor(stamp, predecessor, predecessor));
        var bridge = new WorkspaceRoamingRuleEnvironmentBridge(retainedStore, owners, resolver, queries);
        using (var exported = bridge.Export(owners.Capture(), finalized.Id))
        using (var review = bridge.ReviewLocalCapture(owners.Capture(), exported))
        {
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Available, review.Result.Outcome,
                string.Join(",", review.Result.Blockers ?? []));
            var captured = bridge.ConfirmLocalCapture(review);
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, captured.Outcome,
                string.Join(",", captured.Blockers ?? []));
        }
        var closure = retainedStore.ExportCurrentRuleEnvironmentClosure(owners, owners.Capture(), finalized.Id,
            WorkspacePrivateRuleSourceClosureBinding.MaximumBytes, resolver, Chummer5aLegacyImportCompatibility.ProfileV2);
        bytes = File.ReadAllBytes(path);
        writeTime = File.GetLastWriteTimeUtc(path);
        string offline = sources + "-native-finalization-offline";
        Directory.Move(sources, offline);
        try
        {
            var reopenedStore = FileWorkspaceStore.CreateWithRetainedRuleSources(directory,
                new XmlCharacterFileQueries(new CharacterFileService()), new FileWorkspaceStore.OriginTrustDomain(trust));
            var currentTarget = reopenedStore.ReadContinuationStorageTarget(stamp.Owner, finalized.Id);
            Assert.IsTrue(currentTarget.Success, currentTarget.Error);
            Assert.AreEqual(WorkspaceOperationOutcome.Success, currentTarget.Outcome);
            var current = currentTarget.Value!;
            Assert.AreNotEqual(predecessor.IncarnationId, current.IncarnationId);
            Assert.AreEqual(predecessor with { IncarnationId = current.IncarnationId }, current,
                "Local capture must preserve the saved snapshot and storage slot.");
            var continuation = new WorkspaceContinuationExportService(reopenedStore, owners);
            Assert.IsTrue(continuation.IsLocalCaptureSuccessor(stamp, predecessor, current),
                "The original saved local sync base must survive capture and reopening.");
            var invalidPredecessors = new[]
            {
                predecessor with { SlotGeneration = Guid.NewGuid().ToString("N") },
                predecessor with { IncarnationId = Guid.NewGuid().ToString("N") },
                predecessor with { WorkspaceId = new CharacterWorkspaceId(Guid.NewGuid().ToString("N")) },
                predecessor with { OwnerId = "another-owner" },
                predecessor with { SnapshotDigest = new string('0', 64) },
                predecessor with { SavedRevision = predecessor.SavedRevision - 1 },
                predecessor with { ContentRevision = predecessor.ContentRevision + 1,
                    SavedRevision = predecessor.SavedRevision + 1 }
            };
            foreach (var invalid in invalidPredecessors)
                Assert.IsFalse(continuation.IsLocalCaptureSuccessor(stamp, invalid, current),
                    JsonSerializer.Serialize(invalid));
            Assert.IsFalse(continuation.IsLocalCaptureSuccessor(stamp, predecessor,
                current with { SnapshotDigest = new string('0', 64) }),
                "A caller-supplied current target must match the freshly admitted stored target.");
            var reopened = reopenedStore.WithCurrentRuleEnvironment(owners, owners.Capture(), finalized.Id, (saved, _) =>
            {
                // Capture establishes a new local history boundary. The original
                // receipt is preserved as history, but cannot authorize local replay.
                var archived = saved.Document.AuxiliaryState.CharacterCreationFinalizationReceipts!.Single().Receipt;
                Assert.AreEqual(JsonSerializer.Serialize(replay.Value), JsonSerializer.Serialize(archived));
                Assert.IsNotNull(saved.LocalHistory);
                Assert.IsTrue(saved.LocalHistory!.IsImportedRevision(archived.ContentRevision));
                Assert.IsFalse(saved.CanReplayReceipt(archived.ContentRevision));
                var retainedReplay = CharacterCreationFinalizationTransaction.Lookup(saved, command);
                Assert.IsNotNull(retainedReplay);
                Assert.AreEqual(CharacterCreationFinalizationOutcomes.Unavailable, retainedReplay!.Outcome,
                    string.Join(",", retainedReplay.Blockers));
                Assert.IsNull(retainedReplay.Value);
                Assert.AreEqual(CharacterCreationFinalizationBlockers.IdempotencyConflict,
                    retainedReplay.Blockers.Single());
                return saved;
            });
            AssertFinalizedGroupUnchanged(finalized, reopened);
            var exported = reopenedStore.ExportCurrentRuleEnvironmentClosure(owners, owners.Capture(), finalized.Id,
                WorkspacePrivateRuleSourceClosureBinding.MaximumBytes, resolver, Chummer5aLegacyImportCompatibility.ProfileV2);
            CollectionAssert.AreEqual(closure.ExportPrivateBytes(), exported.ExportPrivateBytes());
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(path));
            Assert.AreEqual(writeTime, File.GetLastWriteTimeUtc(path));
        }
        finally { Directory.Move(offline, sources); }
    }

    private static void AssertFinalizedGroupUnchanged(WorkspaceStoredDocument expected, WorkspaceStoredDocument actual)
    {
        Assert.AreEqual(expected.ContentRevision, actual.ContentRevision);
        Assert.AreEqual(expected.SavedRevision, actual.SavedRevision);
        Assert.AreEqual(expected.Document.Content, actual.Document.Content);
        Assert.IsNotNull(actual.Document.AuxiliaryState.CharacterCreationFinalizationArchive);
        Assert.IsNotNull(actual.Document.AuxiliaryState.CharacterCreationFinalizationReceipts);
        Assert.AreEqual(JsonSerializer.Serialize(expected.Document.AuxiliaryState),
            JsonSerializer.Serialize(actual.Document.AuxiliaryState));
    }

    [TestMethod]
    public void AppliedAmend9976_SaveCurrent_unsaved_metadata_rejects_changed_callback_observation_then_reopens_exact_checkpoint()
    {
        using var f = new SavedRunner(false);
        var original = f.Export();
        f.StageAmend();
        using (var review = f.Service.ReviewAuthoredUpdate(f.Owners.Capture(), original.Binding, f.Resolver()))
        {
            Assert.IsNotNull(review.UpdatePreview, string.Join(",", review.Result.Blockers ?? []));
            var applied = f.Service.Confirm(review, true);
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, applied.Outcome,
                string.Join(",", applied.Blockers ?? []));
        }
        Assert.AreEqual(80m, f.Quote());
        var before = f.ReadCurrent();
        Assert.AreEqual(before.ContentRevision, before.SavedRevision);
        // All subsequent metadata, receipt and reopen reads must use the retained amendments.
        Directory.Delete(f.Sources, true);
        var files = new CharacterFileService();
        var codecs = new Chummer.Rulesets.Hosting.RulesetWorkspaceCodecResolver(
            [new Chummer.Rulesets.Sr5.Sr5WorkspaceCodec(f.Queries,
                new XmlCharacterSectionQueries(new CharacterSectionService()), new XmlCharacterMetadataCommands(files))]);
        var stamp = f.Owners.Capture();
        const string alias = "Unsaved checkpoint <&>9976";
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out var metadataLease));
        using (metadataLease)
        {
            var edited = f.Store.UpdateMetadataCurrent(f.Owners, stamp, metadataLease!, f.Id,
                before.ContentRevision, new UpdateWorkspaceMetadata(null, alias, null), codecs);
            Assert.IsTrue(edited.Success, edited.Error);
            Assert.AreEqual(before.ContentRevision + 1, edited.Value!.ContentRevision);
            Assert.AreEqual(before.SavedRevision, edited.Value.SavedRevision);
        }
        var pending = f.ReadCurrent();
        Assert.AreEqual(before.ContentRevision + 1, pending.ContentRevision);
        Assert.AreEqual(before.SavedRevision, pending.SavedRevision);
        Assert.AreNotEqual(pending.ContentRevision, pending.SavedRevision);
        Assert.AreEqual(alias, XElement.Parse(pending.Document.Content).Element("alias")!.Value);
        Assert.AreEqual(JsonSerializer.Serialize(before.Document.AuxiliaryState),
            JsonSerializer.Serialize(pending.Document.AuxiliaryState));
        var pendingClosure = f.Export();
        var pendingEnvironment = WorkspacePrivateRuleSourceClosure.DecodeForRestore(
            pendingClosure.ExportPrivateBytes(), pendingClosure.Binding, f.Queries, default);
        Assert.IsNotNull(pendingEnvironment.CurrentEnvironment);
        string path = Directory.GetFiles(f.State, f.Id.Value + ".json", SearchOption.AllDirectories).Single();
        byte[] pendingBytes = File.ReadAllBytes(path);
        var pendingWriteTime = File.GetLastWriteTimeUtc(path);
        int receiptCalls = 0;
        WorkspaceSaveReceipt BuildReceipt(WorkspaceStoredDocument saved, Chummer.Contracts.Api.DataExportBundle bundle)
        {
            receiptCalls++;
            Assert.AreEqual(stamp, f.Owners.Capture());
            Assert.AreEqual(1, f.Owners.ActiveLeases);
            Assert.AreEqual(pending.ContentRevision, saved.ContentRevision);
            Assert.AreEqual(pending.SavedRevision, saved.SavedRevision);
            Assert.AreEqual(JsonSerializer.Serialize(pending.Document), JsonSerializer.Serialize(saved.Document));
            Assert.AreEqual(alias, bundle.Profile!.Alias);
            return new(f.Id, saved.Document.Content.Length, saved.Document.PayloadEnvelope.RulesetId,
                ContentRevision: saved.ContentRevision, SavedRevision: saved.ContentRevision);
        }
        // Both attempts retain the caller's original lease; this fixture refuses nested acquisition.
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out var saveLease));
        using (saveLease)
        {
            try
            {
                var refused = f.Store.SaveCurrent(f.Owners, stamp, saveLease!, f.Id, pending.ContentRevision,
                    codecs, (saved, bundle) =>
                    {
                        var receipt = BuildReceipt(saved, bundle);
                        File.SetLastWriteTimeUtc(path, pendingWriteTime.AddMinutes(1));
                        Assert.AreNotEqual(pendingWriteTime, File.GetLastWriteTimeUtc(path));
                        return receipt;
                    });
                Assert.IsFalse(refused.Success);
                Assert.IsNull(refused.Value);
                Assert.AreEqual(WorkspaceOperationOutcome.Unavailable, refused.OperationOutcome);
                Assert.AreEqual(1, receiptCalls);
                // Refusal must leave the unsaved revision, document and retained binding byte-for-byte intact.
                CollectionAssert.AreEqual(pendingBytes, File.ReadAllBytes(path));
            }
            finally { File.SetLastWriteTimeUtc(path, pendingWriteTime); }
            var committed = f.Store.SaveCurrent(f.Owners, stamp, saveLease!, f.Id, pending.ContentRevision,
                codecs, BuildReceipt);
            Assert.IsTrue(committed.Success, committed.Error);
            Assert.AreEqual(WorkspaceOperationOutcome.Success, committed.OperationOutcome);
            Assert.AreEqual(pending.ContentRevision, committed.Value!.ContentRevision);
            Assert.AreEqual(pending.ContentRevision, committed.Value.SavedRevision);
            Assert.AreEqual(2, receiptCalls);
            Assert.AreEqual(stamp, f.Owners.Capture());
            Assert.AreEqual(1, f.Owners.ActiveLeases);
        }
        Assert.AreEqual(0, f.Owners.ActiveLeases);
        var checkpoint = f.ReadCurrent();
        Assert.AreEqual(pending.ContentRevision, checkpoint.ContentRevision);
        Assert.AreEqual(pending.ContentRevision, checkpoint.SavedRevision);
        Assert.AreEqual(JsonSerializer.Serialize(pending.Document), JsonSerializer.Serialize(checkpoint.Document));
        var savedClosure = f.Export();
        var savedEnvironment = WorkspacePrivateRuleSourceClosure.DecodeForRestore(
            savedClosure.ExportPrivateBytes(), savedClosure.Binding, f.Queries, default);
        Assert.IsNotNull(savedEnvironment.CurrentEnvironment);
        Assert.AreEqual(JsonSerializer.Serialize(pendingEnvironment.CurrentEnvironment! with { SavedRevision = pending.ContentRevision }),
            JsonSerializer.Serialize(savedEnvironment.CurrentEnvironment));
        CollectionAssert.AreEquivalent(pendingEnvironment.Captures.Keys.ToArray(), savedEnvironment.Captures.Keys.ToArray());
        f.Reopen();
        var reopened = f.ReadCurrent();
        Assert.AreEqual(checkpoint.ContentRevision, reopened.ContentRevision);
        Assert.AreEqual(checkpoint.SavedRevision, reopened.SavedRevision);
        Assert.AreEqual(JsonSerializer.Serialize(checkpoint.Document), JsonSerializer.Serialize(reopened.Document));
        Assert.AreEqual(savedClosure.Binding, f.Export().Binding);
        CollectionAssert.AreEqual(savedClosure.ExportPrivateBytes(), f.Export().ExportPrivateBytes());
        Assert.AreEqual(WorkspaceOperationOutcome.Unavailable, f.Store.Get(f.Id).Outcome);
        Assert.AreEqual(80m, f.Quote());
    }

    [TestMethod]
    public void AppliedAmend9976_Alias10141_Literal_metadata_checkpoints_and_preserves_history_offline()
    {
        using var f = new SavedRunner(false, authenticatedHistory: true);
        var before = f.ReadCurrent();
        var closure = f.Export();
        // Alias mutation must use retained sources even with all ambient files gone.
        Directory.Delete(f.Sources, true);
        const string alias = "  Alias <&>\r\n10141  ";
        var receipt = EditAlias10141(f.Store, f.Owners, f.Id, before.ContentRevision, alias);
        var after = f.ReadCurrent();
        AssertAliasChange10141(before, after, alias, receipt);
        var edited = f.Export();
        AssertAliasHistory10141(closure, edited, f.Queries);
        Assert.AreEqual(10m, f.Quote());
        f.Reopen();
        CollectionAssert.AreEqual(edited.ExportPrivateBytes(), f.Export().ExportPrivateBytes());
        Assert.AreEqual(after.ContentRevision, f.ReadCurrent().SavedRevision);
        Assert.AreEqual(10m, f.Quote());

        // Clearing an alias remains legal when the existing name supplies display identity.
        Assert.IsFalse(string.IsNullOrWhiteSpace(XElement.Parse(after.Document.Content).Element("name")?.Value));
        var cleared = EditAlias10141(f.Store, f.Owners, f.Id, after.ContentRevision, "");
        AssertAliasChange10141(after, f.ReadCurrent(), "", cleared);
    }

    [TestMethod]
    public void AppliedAmend9976_Alias10141_Refuses_noop_invalid_stale_owner_revision_source_and_binding()
    {
        using var f = new SavedRunner(false, authenticatedHistory: true);
        var saved = f.ReadCurrent();
        string path = Directory.GetFiles(f.State, f.Id.Value + ".json", SearchOption.AllDirectories).Single();
        byte[] bytes = File.ReadAllBytes(path);
        var stamp = f.Owners.Capture();
        var request = new WorkspaceWizardRequest(f.Id, saved.ContentRevision, Guid.NewGuid(), new WorkspaceAliasEdit("reviewed alias"));
        WorkspaceWizardCommand command;
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            IWorkspaceWizardMutationCapability typed = f.Store;
            foreach (string? alias in new[] { null, new string('a', WorkspaceAliasEdit.MaximumAliasLength + 1), "bad\0alias",
                XElement.Parse(saved.Document.Content).Element("alias")?.Value ?? "" })
                Assert.AreEqual(WorkspaceWizardOutcome.Rejected, typed.PreviewWizardMutation(f.Owners, stamp, lease!,
                    request with { Action = new WorkspaceAliasEdit(alias!) }).Outcome);
            Assert.AreEqual(WorkspaceWizardOutcome.Rejected, typed.PreviewWizardMutation(f.Owners, stamp, lease!,
                request with { ExpectedContentRevision = saved.ContentRevision - 1 }).Outcome);
            var preview = typed.PreviewWizardMutation(f.Owners, stamp, lease!, request);
            Assert.AreEqual(WorkspaceWizardOutcome.Available, preview.Outcome, preview.Error);
            command = preview.Command!;
            Assert.AreEqual(WorkspaceWizardOutcome.Rejected, typed.CommitWizardMutation(f.Owners, stamp, lease!,
                command with { BindingDigest = new string('0', 64) }).Outcome);
            Assert.AreEqual(WorkspaceWizardOutcome.Rejected, typed.CommitWizardMutation(f.Owners, stamp, lease!,
                command with { Request = request with { Action = new WorkspaceAliasEdit("substituted alias") } }).Outcome);
            Assert.AreEqual(WorkspaceWizardOutcome.Rejected, typed.CommitWizardMutation(f.Owners, stamp, lease!,
                command with { Request = request with { WorkspaceId = new CharacterWorkspaceId(Guid.NewGuid().ToString("N")) } }).Outcome);
        }
        CollectionAssert.AreEqual(bytes, File.ReadAllBytes(path));

        // Same owner, newer login/transition stamp: old authority is still stale.
        f.Owners.Set(stamp.Owner);
        Assert.IsTrue(f.Owners.TryAcquire(f.Owners.Capture(), out var freshLease));
        using (freshLease)
        {
            Assert.AreEqual(WorkspaceWizardOutcome.Rejected,
                f.Store.CommitWizardMutation(f.Owners, stamp, freshLease!, command).Outcome);
            // A command reviewed under the old stamp cannot be rebound by supplying the new stamp.
            Assert.AreEqual(WorkspaceWizardOutcome.Rejected,
                f.Store.CommitWizardMutation(f.Owners, f.Owners.Capture(), freshLease!, command).Outcome);
        }
        f.Owners.Set(new OwnerScope("install-account-v1:" + new string('b', 64)));
        var foreign = f.Owners.Capture();
        Assert.IsTrue(f.Owners.TryAcquire(foreign, out var foreignLease));
        using (foreignLease)
            Assert.AreEqual(WorkspaceWizardOutcome.Rejected,
                f.Store.PreviewWizardMutation(f.Owners, foreign, foreignLease!, request).Outcome);
        f.Owners.Set(stamp.Owner);
        stamp = f.Owners.Capture();
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out var sourceLease));
        using (sourceLease)
        {
            var preview = f.Store.PreviewWizardMutation(f.Owners, stamp, sourceLease!, request);
            Assert.AreEqual(WorkspaceWizardOutcome.Available, preview.Outcome, preview.Error);
            command = preview.Command!;
        }
        // Remove retained archives after review. Ambient sources must not rescue this command.
        string[] captures = Directory.GetFiles(f.State, "*.bin", SearchOption.AllDirectories);
        Assert.IsTrue(captures.Length > 0);
        foreach (string capture in captures) File.Delete(capture);
        f.Reopen();
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out var refusedLease));
        using (refusedLease)
            Assert.AreEqual(WorkspaceWizardOutcome.Rejected,
                f.Store.CommitWizardMutation(f.Owners, stamp, refusedLease!, command).Outcome);
        CollectionAssert.AreEqual(bytes, File.ReadAllBytes(path));
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void AppliedAmend9976_Wizard_final_publication_reads_record_once_after_original_guards(bool frozenEvaluation)
    {
        using var f = CreateWizardFenceRunner();
        string path = Directory.GetFiles(f.State, f.Id.Value + ".json", SearchOption.AllDirectories).Single();
        var probe = new WizardFenceReadProbe(path);
        var store = f.CreateFaultingStore(probe);
        var stamp = f.Owners.Capture();
        // Reuse the store for two distinct commits: neither transaction may lend a read.
        for (int commit = 1; commit <= 2; commit++)
        {
            var saved = f.ReadCurrent();
            var request = WizardFenceRequest(f.Id, saved, frozenEvaluation);
            Assert.IsTrue(f.Owners.TryAcquire(stamp, out var lease));
            using (lease)
            {
                var preview = store.PreviewWizardMutation(f.Owners, stamp, lease!, request);
                Assert.AreEqual(WorkspaceWizardOutcome.Available, preview.Outcome, preview.Error);
                var result = store.CommitWizardMutation(f.Owners, stamp, lease!, preview.Command!);
                Assert.AreEqual(WorkspaceWizardOutcome.Applied, result.Outcome, result.Error);
                Assert.AreEqual(saved.ContentRevision + 1, result.Receipt!.CommittedRevision);
            }
            Assert.AreEqual(commit, probe.FlushCount);
            Assert.AreEqual(commit, probe.PublicationReads.Count);
            // Gear, sale and specialization original guards each reopen the record.
            // The final wizard/storage fence adds ONE read (formerly two).
            Assert.AreEqual(4, probe.PublicationReads[^1]);
            Assert.AreEqual(saved.ContentRevision + 1, f.ReadCurrent().ContentRevision);
        }
    }

    [DataTestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void AppliedAmend9976_Wizard_final_publication_rejects_record_changed_after_flush(
        bool frozenEvaluation, bool changeAtFinalRead)
    {
        using var f = CreateWizardFenceRunner();
        var saved = f.ReadCurrent();
        string path = Directory.GetFiles(f.State, f.Id.Value + ".json", SearchOption.AllDirectories).Single();
        byte[] before = File.ReadAllBytes(path);
        DateTime beforeTime = File.GetLastWriteTimeUtc(path);
        var changed = System.Text.Json.Nodes.JsonNode.Parse(before)!;
        Assert.AreEqual(saved.ContentRevision, changed["ContentRevision"]!.GetValue<long>());
        changed["ContentRevision"] = saved.ContentRevision + 1;
        byte[] changedBytes = JsonSerializer.SerializeToUtf8Bytes(changed);
        bool mutated = false;
        void ChangeRecord()
        {
            if (mutated) return;
            mutated = true;
            File.WriteAllBytes(path, changedBytes);
            File.SetLastWriteTimeUtc(path, beforeTime);
        }
        var probe = new WizardFenceReadProbe(path,
            afterFlush: () => { if (!changeAtFinalRead) ChangeRecord(); },
            beforeRead: reads => { if (changeAtFinalRead && reads == 4) ChangeRecord(); });
        var store = f.CreateFaultingStore(probe);
        var request = WizardFenceRequest(f.Id, saved, frozenEvaluation);
        var stamp = f.Owners.Capture();
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            var preview = store.PreviewWizardMutation(f.Owners, stamp, lease!, request);
            Assert.AreEqual(WorkspaceWizardOutcome.Available, preview.Outcome, preview.Error);
            // Mutate either in the flush callback or after all three original guards.
            var result = store.CommitWizardMutation(f.Owners, stamp, lease!, preview.Command!);
            Assert.IsTrue(mutated);
            Assert.AreEqual(1, probe.FlushCount);
            Assert.AreEqual(WorkspaceWizardOutcome.Unknown, result.Outcome, result.Error);
            Assert.AreEqual(0, probe.PublicationReads.Count);
            CollectionAssert.AreEqual(changedBytes, File.ReadAllBytes(path));
            File.WriteAllBytes(path, before);
            File.SetLastWriteTimeUtc(path, beforeTime);
            Assert.AreEqual(WorkspaceWizardOutcome.NotFound,
                store.LookupWizardMutation(f.Owners, stamp, lease!, request).Outcome);
        }
    }

    private static SavedRunner CreateWizardFenceRunner()
        => new(false, authenticatedHistory: true, createImport: sources =>
        {
            var character = XElement.Parse(CreatePriorityImport10101(sources));
            character.Element("calendar")?.Remove();
            character.Add(new XElement("calendar", new XElement("week",
                new XElement("guid", Guid.NewGuid().ToString("D")),
                new XElement("year", 2076), new XElement("week", 10),
                new XElement("notes", "Keep this original week"),
                new XElement("notesColor", CharacterCareerCalendarRules.DefaultNotesColor))));
            return character.ToString(SaveOptions.DisableFormatting);
        });

    private static WorkspaceWizardRequest WizardFenceRequest(CharacterWorkspaceId id,
        WorkspaceStoredDocument saved, bool frozenEvaluation)
    {
        if (!frozenEvaluation)
            return new(id, saved.ContentRevision, Guid.NewGuid(), new WorkspaceAliasEdit("fence " + saved.ContentRevision));
        var character = XElement.Parse(saved.Document.Content);
        string[] weeks = character.Element("calendar")?.Elements("week")
            .Select(week => week.ToString(SaveOptions.DisableFormatting)).ToArray() ?? [];
        Assert.IsTrue(CharacterCareerCalendarRules.TryCreateCalendar(true,
            CharacterCareerCalendarRules.PinnedSourceAuthority, weeks, out var calendar));
        var action = new WorkspaceCalendarAdd(calendar.Revision, calendar.SourceAuthorityDigest,
            new CharacterCareerCalendarWeekIdentity(Guid.NewGuid()), 0, 0);
        return new(id, saved.ContentRevision,
            WorkspaceWizardTransaction.OperationIdentity(id, saved.ContentRevision, action), action);
    }

    private sealed class WizardFenceReadProbe(string path, Action? afterFlush = null,
        Action<int>? beforeRead = null) : IFileWorkspaceStoreFaultInjector
    {
        private bool observing;
        private int reads;
        internal int FlushCount { get; private set; }
        internal List<int> PublicationReads { get; } = [];
        public void BeforePrivateRecordRead()
        {
            if (!observing) return;
            reads++;
            beforeRead?.Invoke(reads);
        }
        public void OnStage(FileWorkspaceStoreFaultStage stage, string targetPath, string tempPath)
        {
            if (!string.Equals(path, targetPath, StringComparison.Ordinal)) return;
            if (stage == FileWorkspaceStoreFaultStage.AfterTempFileFlushed)
            {
                FlushCount++;
                reads = 0;
                observing = true;
                afterFlush?.Invoke();
            }
            else if (stage == FileWorkspaceStoreFaultStage.AfterTargetReplaced && observing)
            {
                PublicationReads.Add(reads);
                observing = false;
            }
        }
    }

    [TestMethod]
    public void AppliedAmend9976_Alias10141_Unknown_and_lost_response_use_receipt_lookup_without_reexecution()
    {
        using var f = new SavedRunner(false, authenticatedHistory: true);
        var saved = f.ReadCurrent();
        var stamp = f.Owners.Capture();
        string path = Directory.GetFiles(f.State, f.Id.Value + ".json", SearchOption.AllDirectories).Single();
        byte[] before = File.ReadAllBytes(path);
        var request = new WorkspaceWizardRequest(f.Id, saved.ContentRevision, Guid.NewGuid(), new WorkspaceAliasEdit("uncertain alias"));
        int workspaceFaultCount = 0;
        // Retaining the changed alias capture uses this hook before wizard dispatch.
        // Fail only the workspace record write, after the capture has been admitted.
        var fault = new StageFault9981(FileWorkspaceStoreFaultStage.AfterTempFileFlushed,
            (targetPath, _) =>
            {
                if (!string.Equals(targetPath, path, StringComparison.Ordinal)) return;
                workspaceFaultCount++;
                throw new IOException("test-only wizard workspace publication failure");
            }, throwAfter: false);
        var faulting = f.CreateFaultingStore(fault);
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            var preview = faulting.PreviewWizardMutation(f.Owners, stamp, lease!, request);
            Assert.AreEqual(WorkspaceWizardOutcome.Available, preview.Outcome, preview.Error);
            var attempted = faulting.CommitWizardMutation(f.Owners, stamp, lease!, preview.Command!);
            Assert.AreEqual(WorkspaceWizardOutcome.Unknown, attempted.Outcome, attempted.Error);
            Assert.IsTrue(fault.Hit);
            Assert.AreEqual(1, workspaceFaultCount, "The exact workspace record fault must be reached once.");
        }
        CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
        f.Reopen();
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out var recoveryLease));
        WorkspaceWizardCommand committed;
        using (recoveryLease)
        {
            Assert.AreEqual(WorkspaceWizardOutcome.NotFound,
                f.Store.LookupWizardMutation(f.Owners, stamp, recoveryLease!, request).Outcome);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
            // The uncertain operation is not resubmitted. A separate operation
            // models a successful publication whose response the caller loses.
            request = request with { OperationId = Guid.NewGuid(), Action = new WorkspaceAliasEdit("lost response alias") };
            var preview = f.Store.PreviewWizardMutation(f.Owners, stamp, recoveryLease!, request);
            Assert.AreEqual(WorkspaceWizardOutcome.Available, preview.Outcome, preview.Error);
            committed = preview.Command!;
            _ = f.Store.CommitWizardMutation(f.Owners, stamp, recoveryLease!, committed);
        }
        byte[] published = File.ReadAllBytes(path);
        f.Reopen();
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out var lookupLease));
        using (lookupLease)
        {
            var recovered = f.Store.LookupWizardMutation(f.Owners, stamp, lookupLease!, request);
            Assert.AreEqual(WorkspaceWizardOutcome.Replayed, recovered.Outcome, recovered.Error);
            Assert.AreEqual(saved.ContentRevision + 1, recovered.Receipt!.CommittedRevision);
            CollectionAssert.AreEqual(published, File.ReadAllBytes(path));
            // Explicit idempotency regression, only after read-only reconciliation.
            var duplicate = f.Store.CommitWizardMutation(f.Owners, stamp, lookupLease!, committed);
            Assert.AreEqual(WorkspaceWizardOutcome.Replayed, duplicate.Outcome);
            Assert.AreEqual(recovered.Receipt, duplicate.Receipt);
            Assert.AreEqual(WorkspaceWizardOutcome.Rejected, f.Store.PreviewWizardMutation(f.Owners, stamp, lookupLease!,
                request with { OperationId = Guid.NewGuid() }).Outcome); // original revision is now stale
            Assert.AreEqual(WorkspaceWizardOutcome.Rejected, f.Store.LookupWizardMutation(f.Owners, stamp, lookupLease!,
                request with { Action = new WorkspaceAliasEdit("operation collision") }).Outcome);
            Assert.AreEqual(WorkspaceWizardOutcome.Rejected, f.Store.CommitWizardMutation(f.Owners, stamp, lookupLease!,
                committed with { Request = request with { Action = new WorkspaceAliasEdit("operation collision") } }).Outcome);
        }
        CollectionAssert.AreEqual(published, File.ReadAllBytes(path));
        AssertAliasChange10141(saved, f.ReadCurrent(), "lost response alias",
            f.ReadCurrent().Document.AuxiliaryState.WorkspaceWizardReceipts!.Single());
        Assert.AreEqual(10m, f.Quote());
    }

    [TestMethod]
    public void AppliedAmend9976_Alias10141_Preexisting_request_and_receipt_canonical_bytes_remain_compatible()
    {
        // Frozen pre-alias schema: no new serialized defaults may enter these bytes.
        const string requestJson = """{"WorkspaceId":{"Value":"alias-compat10141"},"ExpectedContentRevision":7,"OperationId":"11111111-2222-3333-4444-555555555555","Action":{"operation":"edge","ExpectedState":{"EdgeUsed":0,"TotalEdge":3,"CanSpend":true,"CanRegain":false,"AvailableEdge":3},"Action":0}}""";
        const string receiptJson = """{"WorkspaceId":{"Value":"alias-compat10141"},"OwnerId":"fixture-owner","OperationId":"11111111-2222-3333-4444-555555555555","CommandDigest":"3133d0385c1c1257abee9973a73fe82c5c347da38afd5d86fe3468305ebd3469","PreviousRevision":7,"CommittedRevision":8,"PayloadDigest":"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb","AttributeReceipt":null,"ReceiptDigest":"c5e05dc69a003fde594a37d67b739afd75f0ad1bab79c3a95067058de40541e6","AttributeCorrection":null}""";
        var request = JsonSerializer.Deserialize<WorkspaceWizardRequest>(requestJson)!;
        Assert.AreEqual(requestJson, JsonSerializer.Serialize(WorkspaceWizardTransaction.Freeze(request)));
        Assert.AreEqual("3133d0385c1c1257abee9973a73fe82c5c347da38afd5d86fe3468305ebd3469", WorkspaceWizardTransaction.RequestDigest(request));
        var receipt = JsonSerializer.Deserialize<WorkspaceWizardReceipt>(receiptJson)!;
        Assert.AreEqual(receiptJson, JsonSerializer.Serialize(receipt));
        Assert.IsTrue(WorkspaceWizardTransaction.ValidLedger(request.WorkspaceId, 8, [receipt]));
        var alias = request with { Action = new WorkspaceAliasEdit(new string('a', WorkspaceAliasEdit.MaximumAliasLength)) };
        Assert.IsTrue(WorkspaceWizardTransaction.Valid(alias));
        Assert.AreEqual(alias, WorkspaceWizardTransaction.Freeze(alias));
        Assert.IsFalse(WorkspaceWizardTransaction.Valid(alias with { Action = new WorkspaceAliasEdit("\ud800") }));
    }

    [TestMethod]
    public void AppliedAmend9976_Condition_change_reopens_once_with_original_rules_and_receipt()
    {
        using var f = new SavedRunner(false, authenticatedHistory: true, createImport: sources =>
        {
            var xml = XElement.Parse(CreatePriorityImport10101(sources));
            xml.SetElementValue("physicalcmfilled", 0);
            xml.SetElementValue("stuncmfilled", 1);
            return xml.ToString(SaveOptions.DisableFormatting);
        });
        var stamp = f.Owners.Capture();
        var before = f.ReadCurrent();
        CharacterConditionMonitorSection ReadMonitor()
        {
            var files = new CharacterFileService();
            var codecs = new Chummer.Rulesets.Hosting.RulesetWorkspaceCodecResolver(
                [new Chummer.Rulesets.Sr5.Sr5WorkspaceCodec(new XmlCharacterFileQueries(files),
                    new XmlCharacterSectionQueries(new CharacterSectionService()), new XmlCharacterMetadataCommands(files))]);
            Assert.IsTrue(f.Owners.TryAcquire(stamp, out var display));
            using (display)
            {
                var result = f.Store.GetCurrentDisplayConditionMonitor(f.Owners, stamp, display!, f.Id, codecs);
                Assert.IsTrue(result.Success, result.Error);
                return result.Value!;
            }
        }
        var monitor = ReadMonitor();
        Assert.IsTrue(monitor.SourceDerivedEditAvailable);
        Assert.AreEqual(0, monitor.PhysicalFilled);
        Assert.AreEqual(1, monitor.StunFilled);
        var edit = new WorkspaceConditionCorrection(true, monitor.PhysicalFilled,
            monitor.PhysicalTrack + monitor.PhysicalOverflow, 3, monitor.SourceAuthorityDigest!, Confirmed: true);
        var request = new WorkspaceWizardRequest(f.Id, before.ContentRevision,
            WorkspaceWizardTransaction.OperationIdentity(f.Id, before.ContentRevision, edit), edit);
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            int thread = Environment.CurrentManagedThreadId;
            int imports = 0, admissions = 0;
            WorkspaceWizardResult preview;
            using (var listener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == "Chummer.Startup.Shell8910",
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
                ActivityStarted = activity =>
                {
                    if (Environment.CurrentManagedThreadId != thread) return;
                    if (activity.OperationName == "record-rule-sources") admissions++;
                    if (activity.OperationName == "record-capture-import") imports++;
                }
            })
            {
                ActivitySource.AddActivityListener(listener);
                preview = f.Store.PreviewWizardMutation(f.Owners, stamp, lease!, request);
            }
            Assert.AreEqual(WorkspaceWizardOutcome.Available, preview.Outcome, preview.Error);
            Assert.AreEqual(2, admissions, "Both retained read boundaries must still run.");
            Assert.AreEqual(1, imports, "The same portable archive should be decoded once per preview.");
            Assert.IsNotNull(preview.Command);
            var path = Directory.GetFiles(f.State, f.Id.Value + ".json", SearchOption.AllDirectories).Single();
            byte[] unchanged = File.ReadAllBytes(path);
            Assert.ThrowsExactly<OperationCanceledException>(() =>
                f.Store.CommitWizardMutation(f.Owners, stamp, lease!, preview.Command!, new CancellationToken(true)));
            var wrongStamp = stamp with { TransitionRevision = stamp.TransitionRevision + 1 };
            Assert.AreEqual(WorkspaceWizardOutcome.Rejected,
                f.Store.CommitWizardMutation(f.Owners, wrongStamp, lease!, preview.Command!).Outcome);
            var wrongSource = edit with { SourceAuthorityDigest = new string('0', 64) };
            var altered = request with
            {
                Action = wrongSource,
                OperationId = WorkspaceWizardTransaction.OperationIdentity(f.Id, before.ContentRevision, wrongSource)
            };
            Assert.AreEqual(WorkspaceWizardOutcome.Rejected,
                f.Store.PreviewWizardMutation(f.Owners, stamp, lease!, altered).Outcome);
            Assert.AreEqual(WorkspaceWizardOutcome.Rejected,
                f.Store.CommitWizardMutation(f.Owners, stamp, lease!,
                    preview.Command! with { BindingDigest = new string('0', 64) }).Outcome);
            CollectionAssert.AreEqual(unchanged, File.ReadAllBytes(path));
            var committed = f.Store.CommitWizardMutation(f.Owners, stamp, lease!, preview.Command!);
            Assert.AreEqual(WorkspaceWizardOutcome.Applied, committed.Outcome, committed.Error);
            Assert.IsNotNull(committed.Receipt);
        }

        f.Reopen();
        var after = f.ReadCurrent();
        Assert.AreEqual(before.ContentRevision + 1, after.ContentRevision);
        Assert.AreEqual(after.ContentRevision, after.SavedRevision);
        var current = ReadMonitor();
        Assert.AreEqual(3, current.PhysicalFilled);
        Assert.AreEqual(1, current.StunFilled);
        Assert.AreEqual(monitor.PhysicalTrack, current.PhysicalTrack);
        Assert.AreEqual(monitor.PhysicalOverflow, current.PhysicalOverflow);
        var receipt = after.Document.AuxiliaryState.WorkspaceWizardReceipts!.Single(r => r.OperationId == request.OperationId);
        Assert.AreEqual(WorkspaceWizardTransaction.RequestDigest(request), receipt.CommandDigest);
        Assert.AreEqual(WorkspaceWizardTransaction.Hash(after.Document.Content), receipt.PayloadDigest);
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out var lookup));
        using (lookup)
        {
            var result = f.Store.LookupWizardMutation(f.Owners, stamp, lookup!, request);
            Assert.AreEqual(WorkspaceWizardOutcome.Replayed, result.Outcome, result.Error);
            Assert.AreEqual(receipt, result.Receipt);
        }
        Assert.AreEqual(after.ContentRevision, f.ReadCurrent().ContentRevision);
    }

    [TestMethod]
    public void AppliedAmend9976_Calendar_add_edit_delete_preserves_retained_rules_and_original_receipts()
    {
        var existingId = new CharacterCareerCalendarWeekIdentity(Guid.Parse("99760000-0000-0000-0000-000000000001"));
        var addedId = new CharacterCareerCalendarWeekIdentity(Guid.Parse("99760000-0000-0000-0000-000000000002"));
        using var f = new SavedRunner(false, authenticatedHistory: true, createImport: sources =>
        {
            var character = XElement.Parse(CreatePriorityImport10101(sources));
            character.Element("calendar")?.Remove();
            character.Add(new XElement("calendar", new XElement("week",
                new XElement("guid", existingId.WeekId.ToString("D")),
                new XElement("year", 2076), new XElement("week", 10),
                new XElement("notes", "Keep this original week"),
                new XElement("notesColor", CharacterCareerCalendarRules.DefaultNotesColor))));
            return character.ToString(SaveOptions.DisableFormatting);
        });
        var original = f.Export();
        f.StageAmend();
        using (var review = f.Service.ReviewAuthoredUpdate(f.Owners.Capture(), original.Binding, f.Resolver()))
        {
            Assert.IsNotNull(review.UpdatePreview, string.Join(",", review.Result.Blockers ?? []));
            var amended = f.Service.Confirm(review, true);
            Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, amended.Outcome,
                string.Join(",", amended.Blockers ?? []));
        }
        Directory.Delete(f.Sources, true);
        var before = f.ReadCurrent();
        var initialCalendar = ReadCalendar(before);
        var originalWeek = initialCalendar.Weeks.Single();
        Assert.AreEqual(existingId, originalWeek.Identity);
        Assert.AreEqual(0, before.Document.AuxiliaryState.WorkspaceWizardReceipts?.Count ?? 0);
        var stamp = f.Owners.Capture();
        var operations = new List<(WorkspaceWizardCommand Command, WorkspaceWizardReceipt Receipt)>();
        string path = Directory.GetFiles(f.State, f.Id.Value + ".json", SearchOption.AllDirectories).Single();

        static CharacterCareerCalendarState ReadCalendar(WorkspaceStoredDocument saved)
        {
            var character = XElement.Parse(saved.Document.Content);
            Assert.IsTrue(bool.Parse(character.Element("created")!.Value));
            Assert.IsTrue(CharacterCareerCalendarRules.TryCreateCalendar(true,
                CharacterCareerCalendarRules.PinnedSourceAuthority,
                character.Element("calendar")!.Elements("week")
                    .Select(week => week.ToString(SaveOptions.DisableFormatting)).ToArray(), out var calendar));
            return calendar;
        }
        static string WithoutCalendar(WorkspaceStoredDocument saved)
        {
            var character = XElement.Parse(saved.Document.Content);
            character.Element("calendar")!.Remove();
            return character.ToString(SaveOptions.DisableFormatting);
        }
        WorkspaceWizardCommand Review(WorkspaceStoredDocument saved, WorkspaceWizardAction action)
        {
            var request = new WorkspaceWizardRequest(f.Id, saved.ContentRevision,
                WorkspaceWizardTransaction.OperationIdentity(f.Id, saved.ContentRevision, action), action);
            Assert.IsTrue(f.Owners.TryAcquire(stamp, out var lease));
            using (lease)
            {
                var preview = f.Store.PreviewWizardMutation(f.Owners, stamp, lease!, request);
                Assert.AreEqual(WorkspaceWizardOutcome.Available, preview.Outcome, preview.Error);
                Assert.IsNotNull(preview.Command);
                return preview.Command!;
            }
        }
        WorkspaceStoredDocument Apply(WorkspaceStoredDocument saved, WorkspaceWizardAction action)
        {
            var command = Review(saved, action);
            WorkspaceWizardReceipt receipt;
            Assert.IsTrue(f.Owners.TryAcquire(stamp, out var lease));
            using (lease)
            {
                var committed = f.Store.CommitWizardMutation(f.Owners, stamp, lease!, command);
                Assert.AreEqual(WorkspaceWizardOutcome.Applied, committed.Outcome, committed.Error);
                Assert.IsNotNull(committed.Receipt);
                receipt = committed.Receipt!;
            }
            var current = f.ReadCurrent();
            Assert.AreEqual(f.Id, current.Id);
            Assert.AreEqual(saved.ContentRevision + 1, current.ContentRevision);
            Assert.AreEqual(current.ContentRevision, current.SavedRevision);
            Assert.AreEqual(before.Document.Format, current.Document.Format);
            Assert.AreEqual(before.Document.RulesetId, current.Document.RulesetId);
            Assert.AreEqual(WithoutCalendar(before), WithoutCalendar(current));
            Assert.AreEqual(JsonSerializer.Serialize(before.Document.AuxiliaryState with { WorkspaceWizardReceipts = null }),
                JsonSerializer.Serialize(current.Document.AuxiliaryState with { WorkspaceWizardReceipts = null }));
            Assert.AreEqual(f.Id, receipt.WorkspaceId);
            Assert.AreEqual(stamp.Owner.NormalizedValue, receipt.OwnerId);
            Assert.AreEqual(command.Request.OperationId, receipt.OperationId);
            Assert.AreEqual(saved.ContentRevision, receipt.PreviousRevision);
            Assert.AreEqual(current.ContentRevision, receipt.CommittedRevision);
            Assert.AreEqual(WorkspaceWizardTransaction.RequestDigest(command.Request), receipt.CommandDigest);
            Assert.AreEqual(WorkspaceWizardTransaction.Hash(current.Document.Content), receipt.PayloadDigest);
            Assert.AreEqual(receipt, current.Document.AuxiliaryState.WorkspaceWizardReceipts!
                .Single(row => row.OperationId == command.Request.OperationId));
            operations.Add((command, receipt));
            Assert.AreEqual(operations.Count, current.Document.AuxiliaryState.WorkspaceWizardReceipts.Count);
            return current;
        }

        var added = Apply(before, new WorkspaceCalendarAdd(initialCalendar.Revision,
            initialCalendar.SourceAuthorityDigest, addedId, 0, 0));
        var addedCalendar = ReadCalendar(added);
        Assert.AreEqual(2, addedCalendar.Weeks.Count);
        Assert.AreNotEqual(initialCalendar.Revision, addedCalendar.Revision);
        Assert.AreEqual(originalWeek, addedCalendar.Weeks.Single(week => week.Identity == existingId));
        var addedWeek = addedCalendar.Weeks.Single(week => week.Identity == addedId);
        Assert.AreEqual(2076, addedWeek.Year);
        Assert.AreEqual(11, addedWeek.Week);
        Assert.AreEqual(string.Empty, addedWeek.Notes);
        Assert.AreEqual(CharacterCareerCalendarRules.DefaultNotesColor, addedWeek.NotesColor);
        // This valid review becomes stale when the intervening edit is published.
        var staleDelete = Review(added, new WorkspaceCalendarDelete(addedCalendar.Revision,
            addedCalendar.SourceAuthorityDigest, addedWeek, addedWeek.LogicalRevision, addedWeek.SourceRevision, true));
        const string notes = "Calendar edit <&> with retained rules";
        const string color = "#0066CC";
        var edited = Apply(added, new WorkspaceCalendarEdit(addedCalendar.Revision,
            addedCalendar.SourceAuthorityDigest, addedWeek, addedWeek.LogicalRevision, addedWeek.SourceRevision, notes, color));
        var editedCalendar = ReadCalendar(edited);
        Assert.AreEqual(2, editedCalendar.Weeks.Count);
        Assert.AreNotEqual(addedCalendar.Revision, editedCalendar.Revision);
        Assert.AreEqual(originalWeek, editedCalendar.Weeks.Single(week => week.Identity == existingId));
        var editedWeek = editedCalendar.Weeks.Single(week => week.Identity == addedId);
        Assert.AreEqual(addedWeek.Year, editedWeek.Year);
        Assert.AreEqual(addedWeek.Week, editedWeek.Week);
        Assert.AreEqual(notes, editedWeek.Notes);
        Assert.AreEqual(color, editedWeek.NotesColor);
        Assert.AreNotEqual(addedWeek.LogicalRevision, editedWeek.LogicalRevision);
        Assert.AreNotEqual(addedWeek.SourceRevision, editedWeek.SourceRevision);
        byte[] unchanged = File.ReadAllBytes(path);
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out var staleLease));
        using (staleLease)
        {
            var refused = f.Store.CommitWizardMutation(f.Owners, stamp, staleLease!, staleDelete);
            Assert.AreEqual(WorkspaceWizardOutcome.Rejected, refused.Outcome, refused.Error);
            Assert.IsNull(refused.Receipt);
        }
        CollectionAssert.AreEqual(unchanged, File.ReadAllBytes(path));

        var deleted = Apply(edited, new WorkspaceCalendarDelete(editedCalendar.Revision,
            editedCalendar.SourceAuthorityDigest, editedWeek, editedWeek.LogicalRevision, editedWeek.SourceRevision, true));
        var deletedCalendar = ReadCalendar(deleted);
        CollectionAssert.AreEqual(initialCalendar.Weeks.ToArray(), deletedCalendar.Weeks.ToArray());
        Assert.AreEqual(initialCalendar.Revision, deletedCalendar.Revision);
        Assert.AreEqual(before.ContentRevision + 3, deleted.ContentRevision);
        byte[] published = File.ReadAllBytes(path);
        byte[] snapshot = JsonSerializer.SerializeToUtf8Bytes(deleted);
        f.Reopen();
        var reopened = f.ReadCurrent();
        CollectionAssert.AreEqual(snapshot, JsonSerializer.SerializeToUtf8Bytes(reopened));
        Assert.IsNotNull(reopened.LocalHistory);
        Assert.IsTrue(reopened.LocalHistory!.IsValid(reopened.ContentRevision));
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out var lookupLease));
        using (lookupLease)
        {
            foreach (var (command, receipt) in operations)
            {
                var lookup = f.Store.LookupWizardMutation(f.Owners, stamp, lookupLease!, command.Request);
                Assert.AreEqual(WorkspaceWizardOutcome.Replayed, lookup.Outcome, lookup.Error);
                Assert.AreEqual(receipt, lookup.Receipt);
                var replay = f.Store.CommitWizardMutation(f.Owners, stamp, lookupLease!, command);
                Assert.AreEqual(WorkspaceWizardOutcome.Replayed, replay.Outcome, replay.Error);
                Assert.AreEqual(receipt, replay.Receipt);
                CollectionAssert.AreEqual(published, File.ReadAllBytes(path));
            }
        }
        Assert.AreEqual(80m, f.Quote());
        CollectionAssert.AreEqual(published, File.ReadAllBytes(path));
    }

    [TestMethod]
    public void AppliedAmend9976_Active_skill_receipt_lookup_after_alias_save_is_read_only()
    {
        using var f = new SavedRunner(false, authenticatedHistory: true, createImport: sources =>
        {
            var character = XElement.Parse(CreatePriorityImport10101(sources,
                fundAthletics: true, includeExplicitMember: true));
            character.SetElementValue("karma", 100);
            return character.ToString(SaveOptions.DisableFormatting);
        });
        var before = f.ReadCurrent();
        Assert.IsNotNull(before.LocalHistory);
        Assert.IsTrue(before.LocalHistory!.IsValid(before.ContentRevision));
        Assert.AreEqual(0, XElement.Parse(before.Document.Content).Element("expenses")!.Elements("expense").Count());
        var stamp = f.Owners.Capture();
        var expenseId = Guid.NewGuid();
        CharacterCareerActiveSkillAdvanceQuote skill;
        WorkspaceWizardRequest request;
        Assert.IsTrue(f.Owners.TryAcquire(stamp, out var purchaseLease));
        using (purchaseLease)
        {
            var catalog = f.Store.ReadWizardAdvancement(f.Owners, stamp, purchaseLease!,
                f.Id, before.ContentRevision, attributes: false);
            Assert.AreEqual(WorkspaceWizardOutcome.Available, catalog.Outcome, catalog.Error);
            skill = catalog.ActiveSkills.Single(row => row.Name == "Pistols");
            Assert.IsTrue(skill.CanAdvance);
            Assert.IsTrue(skill.KarmaCost > 0);
            var purchase = new WorkspaceActiveSkillAdvance(skill, skill.RuleDigest, true, expenseId,
                new DateTime(2026, 12, 14, 12, 0, 0, DateTimeKind.Unspecified));
            request = new WorkspaceWizardRequest(f.Id, before.ContentRevision,
                WorkspaceWizardTransaction.OperationIdentity(f.Id, before.ContentRevision, purchase), purchase);
            var preview = f.Store.PreviewWizardMutation(f.Owners, stamp, purchaseLease!, request);
            Assert.AreEqual(WorkspaceWizardOutcome.Available, preview.Outcome, preview.Error);
            Assert.IsNotNull(preview.Command);
            // The caller loses the successful purchase response and retains only its exact request.
            _ = f.Store.CommitWizardMutation(f.Owners, stamp, purchaseLease!, preview.Command!);
        }
        var committed = f.ReadCurrent();
        var receipt = committed.Document.AuxiliaryState.WorkspaceWizardReceipts!
            .Single(row => row.OperationId == request.OperationId);
        Assert.AreEqual(before.ContentRevision + 1, committed.ContentRevision);
        Assert.AreEqual(committed.ContentRevision, committed.SavedRevision);
        Assert.AreEqual(before.ContentRevision, receipt.PreviousRevision);
        Assert.AreEqual(committed.ContentRevision, receipt.CommittedRevision);
        Assert.AreEqual(stamp.Owner.NormalizedValue, receipt.OwnerId);
        Assert.AreEqual(WorkspaceWizardTransaction.RequestDigest(request), receipt.CommandDigest);
        Assert.AreEqual(WorkspaceWizardTransaction.Hash(committed.Document.Content), receipt.PayloadDigest);

        const string alias = "unrelated alias after skill purchase";
        _ = EditAlias10141(f.Store, f.Owners, f.Id, committed.ContentRevision, alias);
        f.Reopen();
        var current = f.ReadCurrent();
        Assert.AreEqual(before.ContentRevision + 2, current.ContentRevision);
        Assert.AreEqual(current.ContentRevision, current.SavedRevision);
        Assert.IsNotNull(current.LocalHistory);
        Assert.IsTrue(current.LocalHistory!.IsValid(current.ContentRevision));
        Assert.IsTrue(current.CanReplayReceipt(receipt.CommittedRevision));
        Assert.AreEqual(alias, XElement.Parse(current.Document.Content).Element("alias")!.Value);
        string path = Directory.GetFiles(f.State, f.Id.Value + ".json", SearchOption.AllDirectories).Single();
        byte[] published = File.ReadAllBytes(path);
        byte[] snapshot = JsonSerializer.SerializeToUtf8Bytes(current);
        var lookupStamp = f.Owners.Capture();
        Assert.IsTrue(f.Owners.TryAcquire(lookupStamp, out var lookupLease));
        using (lookupLease)
        {
            var recovered = f.Store.LookupWizardMutation(f.Owners, lookupStamp, lookupLease!, request);
            Assert.AreEqual(WorkspaceWizardOutcome.Replayed, recovered.Outcome, recovered.Error);
            Assert.AreEqual(receipt, recovered.Receipt);
            Assert.AreEqual(before.ContentRevision + 1, recovered.Receipt!.CommittedRevision);
            CollectionAssert.AreEqual(published, File.ReadAllBytes(path));

            var action = (WorkspaceActiveSkillAdvance)request.Action;
            var collision = f.Store.LookupWizardMutation(f.Owners, lookupStamp, lookupLease!,
                request with { Action = action with { ExpenseId = Guid.NewGuid() } });
            Assert.AreEqual(WorkspaceWizardOutcome.Rejected, collision.Outcome, collision.Error);
            Assert.IsNull(collision.Receipt);
            CollectionAssert.AreEqual(published, File.ReadAllBytes(path));
        }
        var after = f.ReadCurrent();
        CollectionAssert.AreEqual(snapshot, JsonSerializer.SerializeToUtf8Bytes(after));
        CollectionAssert.AreEqual(published, File.ReadAllBytes(path));
        Assert.AreEqual(2, after.Document.AuxiliaryState.WorkspaceWizardReceipts!.Count);
        Assert.AreEqual(receipt, after.Document.AuxiliaryState.WorkspaceWizardReceipts
            .Single(row => row.OperationId == request.OperationId));
        var characterAfter = XElement.Parse(after.Document.Content);
        Assert.AreEqual(skill.AvailableKarma - skill.KarmaCost, (int)characterAfter.Element("karma")!);
        var expenses = characterAfter.Element("expenses")!.Elements("expense").ToArray();
        Assert.AreEqual(1, expenses.Length);
        Assert.AreEqual(expenseId, Guid.Parse(expenses[0].Element("guid")!.Value));
        Assert.AreEqual("Karma", expenses[0].Element("type")!.Value);
        Assert.AreEqual(-(decimal)skill.KarmaCost, (decimal)expenses[0].Element("amount")!);
        var savedSkill = characterAfter.Element("newskills")!.Element("skills")!.Elements("skill")
            .Single(row => Guid.Parse(row.Element("guid")!.Value) == skill.Identity.SkillId);
        Assert.AreEqual(skill.Identity.SourceSkillId, Guid.Parse(savedSkill.Element("suid")!.Value));
        Assert.AreEqual(skill.BasePoints, (int)savedSkill.Element("base")!);
        Assert.AreEqual(skill.KarmaPoints + 1, (int)savedSkill.Element("karma")!);
    }

    [TestMethod]
    public void AppliedAmend9976_Wizard_receipt_lookup_distinguishes_local_and_imported_history()
    {
        using var f = new SavedRunner(false, authenticatedHistory: true);
        var before = f.ReadCurrent();
        const string alias = "receipt before import";
        var receipt = EditAlias10141(f.Store, f.Owners, f.Id, before.ContentRevision, alias);
        var committed = f.ReadCurrent();
        var request = new WorkspaceWizardRequest(f.Id, receipt.PreviousRevision, receipt.OperationId, new WorkspaceAliasEdit(alias));
        AssertWizardLookup10141(committed, receipt.OwnerId, request, WorkspaceWizardOutcome.Replayed, receipt);
        _ = EditAlias10141(f.Store, f.Owners, f.Id, committed.ContentRevision, "later local revision");
        var later = f.ReadCurrent();
        Assert.IsNotNull(later.LocalHistory);
        Assert.IsTrue(later.LocalHistory!.IsValid(later.ContentRevision));
        Assert.IsTrue(later.ContentRevision > receipt.CommittedRevision);
        Assert.IsTrue(later.CanReplayReceipt(receipt.CommittedRevision));
        AssertWizardLookup10141(later, receipt.OwnerId, request, WorkspaceWizardOutcome.Replayed, receipt);

        var closure = f.Export();
        var importedStore = FileWorkspaceStore.CreateWithRetainedRuleSources(Path.Combine(f.State, "wizard-imported"),
            f.Queries, new FileWorkspaceStore.OriginTrustDomain(f.Trust));
        var service = new WorkspacePrivateRuleSourceClosureRestoreService(importedStore, f.Owners, f.Queries);
        using var review = service.Review(f.Owners.Capture(), closure.ExportPrivateBytes(), closure.Binding);
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Available, review.Result.Outcome,
            string.Join(",", review.Result.Blockers ?? []));
        var restored = service.Confirm(review, true);
        Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, restored.Outcome,
            string.Join(",", restored.Blockers ?? []));
        var imported = importedStore.WithCurrentRuleEnvironment(f.Owners, f.Owners.Capture(), f.Id, (saved, _) => saved);
        Assert.IsNotNull(imported.LocalHistory);
        Assert.IsTrue(imported.LocalHistory!.IsValid(imported.ContentRevision));
        Assert.IsTrue(imported.LocalHistory.IsImportedRevision(receipt.CommittedRevision));
        Assert.AreEqual(receipt, imported.Document.AuxiliaryState.WorkspaceWizardReceipts!
            .Single(row => row.OperationId == receipt.OperationId));
        AssertWizardLookup10141(imported, receipt.OwnerId, request, WorkspaceWizardOutcome.Rejected);
        AssertWizardLookup10141(imported, receipt.OwnerId, request with { OperationId = Guid.NewGuid() }, WorkspaceWizardOutcome.NotFound);

        _ = EditAlias10141(importedStore, f.Owners, f.Id, imported.ContentRevision, "local revision after import");
        var afterImport = importedStore.WithCurrentRuleEnvironment(f.Owners, f.Owners.Capture(), f.Id, (saved, _) => saved);
        Assert.IsTrue(afterImport.ContentRevision > imported.ContentRevision);
        AssertWizardLookup10141(afterImport, receipt.OwnerId, request, WorkspaceWizardOutcome.Rejected);

        // A later import boundary cannot validate an earlier observation. Keep
        // the original receipt ledger intact; do not edit the history itself.
        var invalidHistory = committed with { LocalHistory = imported.LocalHistory };
        Assert.IsFalse(invalidHistory.LocalHistory!.IsValid(invalidHistory.ContentRevision));
        AssertWizardLookup10141(invalidHistory, receipt.OwnerId, request, WorkspaceWizardOutcome.Rejected);
    }

    [TestMethod]
    public void AppliedAmend9976_Wizard_receipt_lookup_preserves_legacy_replay_on_a_later_revision()
    {
        var (saved, request, receipt) = WizardReceiptFixture10141();
        Assert.IsNull(saved.LocalHistory);
        Assert.IsTrue(saved.ContentRevision > receipt.CommittedRevision);
        AssertWizardLookup10141(saved, receipt.OwnerId, request, WorkspaceWizardOutcome.Replayed, receipt);
    }

    [DataTestMethod]
    [DataRow("owner")]
    [DataRow("request")]
    [DataRow("revision")]
    [DataRow("missing")]
    public void AppliedAmend9976_Wizard_receipt_lookup_preserves_collision_and_missing_behavior(string mismatch)
    {
        var (saved, request, receipt) = WizardReceiptFixture10141();
        string owner = receipt.OwnerId;
        switch (mismatch)
        {
            case "owner": owner = "another-owner"; break;
            case "request": request = request with { Action = new WorkspaceAliasEdit("another alias") }; break;
            case "revision": request = request with { ExpectedContentRevision = saved.ContentRevision }; break;
            case "missing": request = request with { OperationId = Guid.NewGuid() }; break;
        }
        AssertWizardLookup10141(saved, owner, request,
            mismatch == "missing" ? WorkspaceWizardOutcome.NotFound : WorkspaceWizardOutcome.Rejected);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void AppliedAmend9976_Wizard_receipt_lookup_checks_workspace_and_original_revision(bool wrongWorkspace)
    {
        var (saved, request, receipt) = WizardReceiptFixture10141();
        // Keep the command digest exact and the ledger self-consistent so these
        // bindings cannot pass merely because its public hashes are valid.
        receipt = wrongWorkspace
            ? receipt with { WorkspaceId = new CharacterWorkspaceId("another-workspace") }
            : receipt with { PreviousRevision = receipt.PreviousRevision - 1, CommittedRevision = receipt.CommittedRevision - 1 };
        receipt = receipt with { ReceiptDigest = WorkspaceWizardTransaction.Hash(receipt with { ReceiptDigest = "" }) };
        saved = saved with
        {
            Id = receipt.WorkspaceId,
            Document = saved.Document with
            {
                State = saved.Document.State with
                {
                    AuxiliaryState = saved.Document.AuxiliaryState with { WorkspaceWizardReceipts = [receipt] }
                }
            }
        };
        Assert.AreEqual(WorkspaceWizardTransaction.RequestDigest(request), receipt.CommandDigest);
        AssertWizardLookup10141(saved, receipt.OwnerId, request, WorkspaceWizardOutcome.Rejected);
    }

    private static (WorkspaceStoredDocument Saved, WorkspaceWizardRequest Request, WorkspaceWizardReceipt Receipt)
        WizardReceiptFixture10141()
    {
        var request = new WorkspaceWizardRequest(new CharacterWorkspaceId("wizard-replay10141"), 7,
            Guid.Parse("11111111-2222-3333-4444-555555555555"), new WorkspaceAliasEdit("saved alias"));
        var document = new WorkspaceDocument("<character><alias>saved alias</alias></character>", "sr5");
        var receipt = new WorkspaceWizardReceipt(request.WorkspaceId, "fixture-owner", request.OperationId,
            WorkspaceWizardTransaction.RequestDigest(request), 7, 8, WorkspaceWizardTransaction.Hash(document.Content), null, "", null);
        receipt = receipt with { ReceiptDigest = WorkspaceWizardTransaction.Hash(receipt) };
        document = document with
        {
            State = document.State with
            {
                AuxiliaryState = document.AuxiliaryState with { WorkspaceWizardReceipts = [receipt] }
            }
        };
        return (new WorkspaceStoredDocument(request.WorkspaceId, document, 9, 9, DateTimeOffset.UnixEpoch), request, receipt);
    }

    private static void AssertWizardLookup10141(WorkspaceStoredDocument saved, string owner, WorkspaceWizardRequest request,
        WorkspaceWizardOutcome outcome, WorkspaceWizardReceipt? receipt = null)
    {
        Assert.IsTrue(WorkspaceWizardTransaction.ValidLedger(saved.Id, saved.ContentRevision,
            saved.Document.AuxiliaryState.WorkspaceWizardReceipts));
        byte[] before = JsonSerializer.SerializeToUtf8Bytes(saved);
        var result = WorkspaceWizardTransaction.Lookup(saved, owner, request);
        Assert.AreEqual(outcome, result.Outcome, result.Error);
        Assert.AreEqual(receipt, result.Receipt);
        CollectionAssert.AreEqual(before, JsonSerializer.SerializeToUtf8Bytes(saved));
    }

    internal static WorkspaceWizardReceipt EditAlias10141(FileWorkspaceStore store, IOwnerContextLeaseAccessor owners,
        CharacterWorkspaceId id, long revision, string alias)
    {
        var stamp = owners.Capture();
        Assert.IsTrue(owners.TryAcquire(stamp, out var lease));
        using (lease)
        {
            IWorkspaceWizardMutationCapability typed = store;
            var request = new WorkspaceWizardRequest(id, revision, Guid.NewGuid(), new WorkspaceAliasEdit(alias));
            var preview = typed.PreviewWizardMutation(owners, stamp, lease!, request);
            Assert.AreEqual(WorkspaceWizardOutcome.Available, preview.Outcome, preview.Error);
            Assert.IsNotNull(preview.Command);
            var result = typed.CommitWizardMutation(owners, stamp, lease!, preview.Command!);
            Assert.AreEqual(WorkspaceWizardOutcome.Applied, result.Outcome, result.Error);
            Assert.IsNotNull(result.Receipt);
            Assert.AreEqual(WorkspaceWizardTransaction.RequestDigest(request), result.Receipt!.CommandDigest);
            Assert.AreEqual(stamp.Owner.NormalizedValue, result.Receipt.OwnerId);
            return result.Receipt;
        }
    }

    internal static void AssertAliasChange10141(WorkspaceStoredDocument before, WorkspaceStoredDocument after,
        string alias, WorkspaceWizardReceipt receipt)
    {
        Assert.AreEqual(before.ContentRevision + 1, after.ContentRevision);
        Assert.AreEqual(after.ContentRevision, after.SavedRevision);
        Assert.AreEqual(before.ContentRevision, receipt.PreviousRevision);
        Assert.AreEqual(after.ContentRevision, receipt.CommittedRevision);
        Assert.AreEqual(WorkspaceWizardTransaction.Hash(after.Document.Content), receipt.PayloadDigest);
        var expected = XDocument.Parse(before.Document.Content, LoadOptions.PreserveWhitespace);
        expected.Root!.SetElementValue("alias", alias);
        var actual = XDocument.Parse(after.Document.Content, LoadOptions.PreserveWhitespace);
        Assert.AreEqual(alias, actual.Root!.Element("alias")!.Value);
        Assert.IsTrue(XNode.DeepEquals(expected.Root, actual.Root), "Unrelated XML must be preserved.");
        Assert.AreEqual(before.Document.Format, after.Document.Format);
        Assert.AreEqual(before.Document.RulesetId, after.Document.RulesetId);
        Assert.AreEqual(JsonSerializer.Serialize(before.LocalHistory), JsonSerializer.Serialize(after.LocalHistory));
        Assert.AreEqual(JsonSerializer.Serialize(before.DelegatedGmHistorySegmentStarts), JsonSerializer.Serialize(after.DelegatedGmHistorySegmentStarts));
        Assert.AreEqual(before.HasDelegatedGmHistory, after.HasDelegatedGmHistory);
        var oldRows = before.Document.AuxiliaryState.WorkspaceWizardReceipts ?? [];
        var newRows = after.Document.AuxiliaryState.WorkspaceWizardReceipts!;
        Assert.AreEqual(oldRows.Count + 1, newRows.Count);
        Assert.AreEqual(JsonSerializer.Serialize(oldRows), JsonSerializer.Serialize(newRows.Take(oldRows.Count)));
        Assert.AreEqual(receipt, newRows.Last());
        Assert.IsTrue(WorkspaceWizardTransaction.ValidLedger(after.Id, after.ContentRevision, newRows));
        Assert.AreEqual(JsonSerializer.Serialize(before.Document.AuxiliaryState),
            JsonSerializer.Serialize(after.Document.AuxiliaryState with { WorkspaceWizardReceipts = before.Document.AuxiliaryState.WorkspaceWizardReceipts }));
    }

    internal static void AssertAliasHistory10141(WorkspacePrivateRuleSourceClosure before,
        WorkspacePrivateRuleSourceClosure after, ICharacterFileQueries queries)
    {
        var oldState = WorkspacePrivateRuleSourceClosure.DecodeForRestore(before.ExportPrivateBytes(), before.Binding, queries, default);
        var newState = WorkspacePrivateRuleSourceClosure.DecodeForRestore(after.ExportPrivateBytes(), after.Binding, queries, default);
        var oldHistory = oldState.AuthenticatedHistory!.Transitions;
        var newHistory = newState.AuthenticatedHistory!.Transitions;
        Assert.AreEqual(oldHistory.Length + 1, newHistory.Length);
        CollectionAssert.AreEqual(JsonSerializer.SerializeToUtf8Bytes(oldHistory), JsonSerializer.SerializeToUtf8Bytes(newHistory[..^1]));
        Assert.IsTrue(oldState.Captures.Keys.All(newState.Captures.ContainsKey));
        foreach (var pair in oldState.Captures)
            CollectionAssert.AreEqual(pair.Value.ExportPrivateInputs(), newState.Captures[pair.Key].ExportPrivateInputs());
    }

    private sealed class SavedRunner : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "chummer-amend9976-" + Guid.NewGuid().ToString("N"));
        private readonly string _fixture = AppliedAmendFixtureData.FixtureRoot;
        internal string Sources => Path.Combine(_root, "selected");
        internal string State => Path.Combine(_root, "state");
        internal readonly Owners9976 Owners = new();
        internal readonly XmlCharacterFileQueries Queries = new(new CharacterFileService());
        internal CharacterWorkspaceId Id { get; }
        internal FileWorkspaceStore Store { get; private set; } = null!;
        internal WorkspacePrivateRuleSourceClosureRestoreService Service { get; private set; } = null!;
        internal string Trust => Path.Combine(_root, "trust");

        internal SavedRunner(bool reverse, bool authenticatedHistory = false, Func<string, string>? createImport = null,
            bool nativeDisplayEnvelope = false, OwnerScope? owner = null)
        {
            if (OperatingSystem.IsWindows()) RequireOrdinaryWindows9981();
            if (owner is { } scope) Owners.Set(scope);
            string source = AppliedAmendFixtureData.BaseSourcesRoot;
            Directory.CreateDirectory(_root);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(_root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            CopyXml(Path.Combine(source, "data"), Path.Combine(Sources, "data"));
            CopyXml(Path.Combine(source, "lang"), Path.Combine(Sources, "lang"));
            CopyXml(Path.Combine(_fixture, "initialize", "data"), Path.Combine(Sources, "data"));
            CopyXml(Path.Combine(_fixture, "baseline", "customdata"), Path.Combine(Sources, "customdata"));
            string xml = (createImport ?? CreatePriorityImport10101)(Sources);
            if (reverse)
            {
                var character = XElement.Parse(xml);
                character.Element("customdatadirectorynames")!.ReplaceNodes(new XElement("directoryname", "Seed9967"),
                    new XElement("directoryname", "Second"), new XElement("directoryname", "First"));
                xml = character.ToString(SaveOptions.DisableFormatting);
                string settingsPath = Path.Combine(Sources, "data", "settings-all-sources.xml");
                var settings = XDocument.Load(settingsPath);
                foreach (var row in settings.Descendants("customdatadirectoryname"))
                    if (row.Element("directoryname")?.Value is "First" or "Second")
                        row.Element("order")!.Value = row.Element("directoryname")!.Value == "First" ? "2" : "1";
                settings.Save(settingsPath);
            }
            var aux = WorkspaceDocumentAuxiliaryState.Empty with
            { ExtensionData = new Dictionary<string, JsonElement> { ["fixtureUnknown9976"] = JsonSerializer.SerializeToElement(new { keep = "unchanged" }) } };
            Reopen();
            var document = nativeDisplayEnvelope
                ? new WorkspaceDocument(new WorkspacePayloadEnvelope("sr5", 1, "sr5/chum5-xml", xml))
                : new WorkspaceDocument(xml, "sr5");
            var created = Owners.Current.IsLocalSingleUser ? Store.CreateWorkspaceDocument(document)
                : Store.CreateWorkspaceDocument(Owners.Current, document);
            Assert.IsTrue(created.Success, created.Error); Id = created.Entry!.Value.Id;
            var checkpoint = Owners.Current.IsLocalSingleUser ? Store.SaveCheckpoint(Id, created.Entry.Value.ContentRevision)
                : Store.SaveCheckpoint(Owners.Current, Id, created.Entry.Value.ContentRevision);
            Assert.IsTrue(checkpoint.Success, checkpoint.Error);
            // Generic creation deliberately rejects auxiliary state. Seed the unknown
            // portable field through the supported full-continuation review/restore,
            // which validates the owner, complete history, source and target fences.
            var read = Owners.Current.IsLocalSingleUser ? Store.ReadContinuation(Id) : Store.ReadContinuation(Owners.Current, Id);
            Assert.IsTrue(read.Success, read.Error);
            var snapshotWithAux = read.Value! with
            {
                Workspace = read.Value!.Workspace with
                {
                    Document = document with { State = document.State with { AuxiliaryState = aux } }
                }
            };
            byte[] bootstrapBytes = WorkspaceContinuationCodec.Encode(new(snapshotWithAux,
                WorkspaceContinuationSnapshotDigest.Compute(snapshotWithAux)),
                WorkspacePrivateRuleSourceClosureBinding.MaximumContinuationBytes);
            Directory.Delete(State, true); Reopen();
            var bootstrap = new WorkspaceContinuationRestoreService(Store, Owners, Resolver(), Queries,
                new XmlLifeModulesCatalogService(Path.Combine(Sources, "data", "lifemodules.xml")),
                WorkspacePrivateRuleSourceClosureBinding.MaximumContinuationBytes);
            try
            {
                using var bootstrapReview = bootstrap.Review(Owners.Capture(), bootstrapBytes);
                Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Available, bootstrapReview.Result.Outcome,
                    string.Join(",", bootstrapReview.Result.Blockers ?? []));
                var bootstrapResult = bootstrap.Confirm(bootstrapReview, true);
                Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, bootstrapResult.Outcome,
                    string.Join(",", bootstrapResult.Blockers ?? []));
                Assert.AreEqual(WorkspaceContinuationRestoreOutcome.ReviewConsumed, bootstrap.Confirm(bootstrapReview, true).Outcome);
            }
            finally { CryptographicOperations.ZeroMemory(bootstrapBytes); }
            var restored = Owners.Current.IsLocalSingleUser ? Store.Get(Id) : Store.Get(Owners.Current, Id);
            Assert.AreEqual(JsonSerializer.Serialize(aux), JsonSerializer.Serialize(restored.Value!.Document.AuxiliaryState));
            var closure = Export();
            // A test-owned, genuinely signed history prefix is installed through
            // Core's normal import in a fresh store; no persisted record is edited.
            if (authenticatedHistory)
            {
                var d = WorkspacePrivateRuleSourceClosure.DecodeForRestore(closure.ExportPrivateBytes(), closure.Binding, Queries, default);
                var snapshot = d.Snapshot.Workspace;
                var doc = snapshot.Document;
                var state = new WorkspaceHistoricalState(doc.Format.ToString(), JsonSerializer.Serialize(doc.PayloadEnvelope),
                    JsonSerializer.Serialize(doc.AuxiliaryState), CharacterCareerMartialAcquisitionTransaction.SourceDigest(doc),
                    WorkspaceDocumentAuxiliaryStateDigest.Compute(doc.AuxiliaryState), CharacterCareerMartialAcquisitionTransaction.Hash(doc.Content));
                var trust = new FileWorkspaceStore.OriginTrustDomain(Trust);
                var observation = new WorkspaceHistoricalObservation(1, trust.OriginId, Owners.Current.NormalizedValue, Owners.Current.IsLocalSingleUser,
                    Id.Value, Guid.NewGuid().ToString("N"), "", snapshot.ContentRevision, snapshot.ContentRevision,
                    snapshot.SavedRevision, snapshot.SavedRevision, state, state,
                    d.CurrentEnvironment!.CaptureDigest, d.CurrentEnvironment.CaptureDigest, null);
                var signed = trust.Sign(observation);
                Assert.IsTrue(trust.Verify(Owners.Current, signed));
                Assert.IsFalse(trust.Verify(Owners.Current,
                    trust.Sign(observation with { LocalSingleUser = !Owners.Current.IsLocalSingleUser })));
                closure = WorkspacePrivateRuleSourceClosure.Create(d.Snapshot, d.Captures.Values.Select(c => c.ExportPrivateInputs()).ToArray(),
                    d.Campaigns, WorkspacePrivateRuleSourceClosureBinding.MaximumBytes, default, d.CurrentEnvironment,
                    new([signed]));
                Directory.Delete(State, true); Reopen();
                using var imported = Service.Review(Owners.Capture(), closure.ExportPrivateBytes(), closure.Binding);
                Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Available, imported.Result.Outcome,
                    string.Join(",", imported.Result.Blockers ?? []));
                var result = Service.Confirm(imported, true);
                Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, result.Outcome, string.Join(",", result.Blockers ?? []));
            }
            else
            {
                var bridge = new WorkspaceRoamingRuleEnvironmentBridge(Store, Owners, Resolver(), Queries);
                using var exported = bridge.Export(Owners.Capture(), Id);
                using var review = bridge.ReviewLocalCapture(Owners.Capture(), exported);
                Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Available, review.Result.Outcome,
                    string.Join(",", review.Result.Blockers ?? []));
                var result = bridge.ConfirmLocalCapture(review);
                Assert.AreEqual(WorkspaceContinuationRestoreOutcome.Applied, result.Outcome, string.Join(",", result.Blockers ?? []));
            }
        }
        internal FileSystemCharacterSourceDataResolver Resolver() => new(new FileSystemContentOverlayCatalogService(Sources, Sources, null));
        internal void StageAmend() => CopyXml(Path.Combine(_fixture, "amended", "customdata"), Path.Combine(Sources, "customdata"));
        internal WorkspacePrivateRuleSourceClosure Export() => Store.ExportCurrentRuleEnvironmentClosure(Owners, Owners.Capture(), Id,
            WorkspacePrivateRuleSourceClosureBinding.MaximumBytes, Resolver(), Chummer5aLegacyImportCompatibility.ProfileV2);
        // Exercise the existing production constructor with the same faults, queries and custody.
        // The public factory cannot combine fault injection with an explicit trust domain.
        internal FileWorkspaceStore CreateFaultingStore(IFileWorkspaceStoreFaultInjector fault)
        {
            Assert.IsTrue(Path.IsPathFullyQualified(State));
            var constructor = typeof(FileWorkspaceStore).GetConstructor(
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
                binder: null,
                types: [typeof(string), typeof(IFileWorkspaceStoreFaultInjector), typeof(ICharacterFileQueries),
                    typeof(FileWorkspaceStore.OriginTrustDomain)],
                modifiers: null);
            Assert.IsNotNull(constructor, "The retained-source production constructor must exist.");
            var trust = new FileWorkspaceStore.OriginTrustDomain(Trust);
            var store = (FileWorkspaceStore)constructor!.Invoke([State, fault, Queries, trust]);
            Assert.AreSame(trust, store.WorkspaceOriginTrust);
            return store;
        }
        internal void Reopen()
        {
            Store = FileWorkspaceStore.CreateWithRetainedRuleSources(State, Queries, new FileWorkspaceStore.OriginTrustDomain(Trust));
            Service = new(Store, Owners, Queries, reviewLifetime: TimeSpan.FromMinutes(30));
        }
        // Retained workspaces require an owner lease and current-source admission; ordinary Get is refused.
        internal WorkspaceStoredDocument ReadCurrent() => Store.WithCurrentRuleEnvironment(Owners, Owners.Capture(), Id,
            (saved, _) => saved);
        internal decimal Quote() => Store.WithCurrentRuleEnvironment(Owners, Owners.Capture(), Id, (saved, resolver) =>
        {
            var gear = Guid.Parse("22222222-2222-2222-2222-222222222222");
            Assert.IsTrue(CharacterCareerGearPurchaseTransaction.TryRead(Owners.Current, saved, gear, resolver,
                CharacterCareerGearPurchaseTransaction.Hash("amend9976-store-fixture"), out var snapshot, out var error), error);
            var request = new CharacterCareerGearPurchaseRequest(Id, Guid.NewGuid(), gear, 0, 1m,
                new DateTime(2026, 11, 23, 12, 0, 0, DateTimeKind.Unspecified));
            Assert.IsTrue(CharacterCareerGearPurchaseTransaction.TryPreview(snapshot!, request, out var preview, out error), error);
            return preview!.Quote.TotalCost;
        });
        public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
        private static void CopyXml(string source, string destination)
        {
            foreach (string file in Directory.EnumerateFiles(source, "*.xml", SearchOption.AllDirectories))
            {
                string target = Path.Combine(destination, Path.GetRelativePath(source, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(file, target, true);
                File.SetAttributes(target, FileAttributes.Normal); // Frozen inputs may be read-only; only the disposable copy is mutable.
            }
        }
    }
}
