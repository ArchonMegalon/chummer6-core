using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Content;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    public void FreshSourceReads4671_successful_fresh_publication_bounds_validation_against_no_nested_reuse()
    {
        using var context = ReputationContext414(preserved: false);
        var writes = new CampaignWriteFault512(() => { });
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, writes);
        var prepared = Prepare518(context, store);
        var proposal = prepared.Command.Proposal;
        var cash = prepared.Command.StartingCash;
        var stamp = prepared.Owners.Capture();
        byte[] before = File.ReadAllBytes(Record418(context));
        // Use the current CampaignReview4582 fixture, including its genuine None
        // policy. Publication must not manufacture Complete coverage or save it.
        Assert.AreEqual(CharacterCreationPolicyRequirement.None, proposal.PolicyRequirement);
        Assert.IsNull(proposal.SourcebookSelection);
        var selected = (FileSystemCharacterSourceDataResolver)context.Resolver
            .ForCreationSourceExecution(proposal.RuleSourceExecutionSchema)!;
        Assert.IsNotNull(selected);

        (FileSystemCharacterSourceDataResolver.SourceInputSnapshotDiagnostics Reads, int Scopes)
            Publish(bool suppressNestedReuse)
        {
            var probe = new FreshSourceReadProbe4671 { SuppressNestedReuse = suppressNestedReuse };
            var service = new OwnerBoundCharacterCreationCompletionService(store, prepared.Owners,
                WrapFreshSourceReads4671(selected, probe), context.Queries);
            var computation = Success425(service.PrepareCompletionReviewWithCampaign(stamp,
                context.WorkspaceId, proposal, cash,
                CharacterCreationCampaignExecutionContext.Capture(prepared.Authority,
                    CharacterCreationCampaignPhase.Review)));
            AssertReviewUnchanged4582(context, store, prepared, writes, before);
            probe.Scopes = 0;
            var fresh = CharacterCreationCampaignExecutionContext.Capture(prepared.Authority,
                CharacterCreationCampaignPhase.Review);
            int campaignReads = prepared.Authority.Reads;
            var review = Success425(service.CompleteCompletionReviewWithCampaign(stamp,
                context.WorkspaceId, proposal, cash, computation, fresh));
            // Read the new publication snapshot, not preparation's cached parses
            // or elapsed time. The ordinary outer scope shares the same files.
            var reads = selected.LastSourceInputSnapshotDiagnostics!;
            Assert.IsNotNull(reads);
            Assert.IsTrue(reads.PhysicalReadCount > 0);
            Assert.IsTrue(reads.ValidationReadCount > 0);
            Assert.IsTrue(reads.ValidationBytesRead > 0L);
            Assert.IsFalse(reads.SourceDriftDetected);
            Assert.IsTrue(reads.PhysicalReadsByPath.Values.All(count => count == 1));
            Assert.AreEqual(JsonSerializer.Serialize(proposal), JsonSerializer.Serialize(review.Proposal));
            Assert.AreNotSame(proposal, review.Proposal);
            Assert.AreEqual(prepared.Command.ProjectionDigest, review.Projection.ProjectionDigest);
            Assert.IsTrue(prepared.Authority.Reads > campaignReads);
            AssertReviewUnchanged4582(context, store, prepared, writes, before);

            var reused = service.CompleteCompletionReviewWithCampaign(stamp, context.WorkspaceId,
                proposal, cash, computation, fresh);
            Assert.AreEqual(CharacterCreationFoundationOutcomes.Conflict, reused.Outcome);
            Assert.IsNull(reused.Value);
            CollectionAssert.AreEqual(new[] { CharacterCreationCompletionReviewSchemas.SnapshotConflict },
                reused.Blockers.ToArray());
            AssertReviewUnchanged4582(context, store, prepared, writes, before);
            return (reads, probe.Scopes);
        }

        var ordinary = Publish(suppressNestedReuse: true);
        var bounded = Publish(suppressNestedReuse: false);
        Assert.AreEqual(1, ordinary.Scopes, "The control keeps the real outer read scope only.");
        Assert.IsTrue(bounded.Scopes > ordinary.Scopes, "Publication must enter nested synchronous scopes.");
        CollectionAssert.AreEqual(ordinary.Reads.PhysicalReadsByPath.OrderBy(row => row.Key, StringComparer.Ordinal).ToArray(),
            bounded.Reads.PhysicalReadsByPath.OrderBy(row => row.Key, StringComparer.Ordinal).ToArray());
        Assert.AreEqual(ordinary.Reads.PhysicalXmlParseCount, bounded.Reads.PhysicalXmlParseCount);
        Assert.IsTrue(bounded.Reads.ValidationReadCount < ordinary.Reads.ValidationReadCount,
            $"Nested publication must reduce real validation reads: {bounded.Reads.ValidationReadCount} vs {ordinary.Reads.ValidationReadCount}.");
        Assert.IsTrue(bounded.Reads.ValidationBytesRead < ordinary.Reads.ValidationBytesRead,
            $"Nested publication must reduce real validation bytes: {bounded.Reads.ValidationBytesRead} vs {ordinary.Reads.ValidationBytesRead}.");
    }

    [TestMethod]
    public void FreshSourceReads4671_observed_same_metadata_ABA_stays_poisoned_and_consumes_publication()
    {
        using var context = ReputationContext414(preserved: false);
        var writes = new CampaignWriteFault512(() => { });
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries, writes);
        var prepared = Prepare518(context, store);
        var proposal = prepared.Command.Proposal;
        var cash = prepared.Command.StartingCash;
        var stamp = prepared.Owners.Capture();
        byte[] before = File.ReadAllBytes(Record418(context));
        Assert.AreEqual(CharacterCreationPolicyRequirement.None, proposal.PolicyRequirement);
        Assert.IsNull(proposal.SourcebookSelection);
        string sourceRoot = Path.Combine(context.Directory, "source");
        // Force byte validation even on filesystems with strong change identity.
        // These are the fixture's copied real sources, not repository source data.
        var resolver = new FileSystemCharacterSourceDataResolver(
            new FileSystemContentOverlayCatalogService(sourceRoot, sourceRoot, null),
            null, useStrongChangeIdentity: false);
        var selected = (FileSystemCharacterSourceDataResolver)resolver
            .ForCreationSourceExecution(proposal.RuleSourceExecutionSchema)!;
        Assert.IsNotNull(selected);
        var probe = new FreshSourceReadProbe4671();
        var service = new OwnerBoundCharacterCreationCompletionService(store, prepared.Owners,
            WrapFreshSourceReads4671(selected, probe), context.Queries);
        var computation = Success425(service.PrepareCompletionReviewWithCampaign(stamp,
            context.WorkspaceId, proposal, cash,
            CharacterCreationCampaignExecutionContext.Capture(prepared.Authority,
                CharacterCreationCampaignPhase.Review)));
        AssertReviewUnchanged4582(context, store, prepared, writes, before);

        string path = Path.Combine(sourceRoot, "data", "priorities.xml");
        byte[] original = File.ReadAllBytes(path);
        DateTime time = File.GetLastWriteTimeUtc(path);
        byte[] changed = (byte[])original.Clone();
        int whitespace = Array.IndexOf(changed, (byte)'\n');
        Assert.IsTrue(whitespace >= 0);
        changed[whitespace] = (byte)'\t'; // Different bytes, identical rules and length.
        bool observed = false;
        probe.Scopes = 0;
        probe.AfterContext = (live, xml) =>
        {
            var captured = selected.LastSourceInputSnapshotDiagnostics!;
            Assert.IsNotNull(captured);
            Assert.IsTrue(captured.PhysicalReadsByPath.ContainsKey(path));
            try
            {
                File.WriteAllBytes(path, changed);
                File.SetLastWriteTimeUtc(path, time);
                Assert.AreEqual(original.LongLength, new FileInfo(path).Length);
                Assert.AreEqual(time, File.GetLastWriteTimeUtc(path));
                Assert.IsNull(live.TryCreateContext(xml), "Explicit admission must observe the changed bytes.");
                var drifted = selected.LastSourceInputSnapshotDiagnostics!;
                Assert.IsTrue(drifted.SourceDriftDetected);
                CollectionAssert.Contains(drifted.DriftedPaths.ToArray(), path);
                Assert.IsTrue(drifted.ValidationReadCount > captured.ValidationReadCount);
                Assert.IsTrue(drifted.ValidationBytesRead > captured.ValidationBytesRead);
                observed = true;
            }
            finally
            {
                File.WriteAllBytes(path, original);
                File.SetLastWriteTimeUtc(path, time);
            }
            Assert.IsNull(live.TryCreateContext(xml), "Restoring A must not revive the same admitted snapshot.");
            Assert.IsTrue(selected.LastSourceInputSnapshotDiagnostics!.SourceDriftDetected);
        };

        var rejected = service.CompleteCompletionReviewWithCampaign(stamp, context.WorkspaceId,
            proposal, cash, computation,
            CharacterCreationCampaignExecutionContext.Capture(prepared.Authority,
                CharacterCreationCampaignPhase.Review));
        Assert.IsTrue(observed, "The mutation must follow real publication context admission.");
        Assert.IsTrue(probe.Scopes > 1, "The poisoned snapshot must belong to a nested synchronous publication scope.");
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Blocked, rejected.Outcome);
        Assert.IsNull(rejected.Value);
        CollectionAssert.AreEqual(new[] { CharacterCreationFinalizationBlockers.DraftAuthorityInvalid },
            rejected.Blockers.ToArray());
        Assert.IsTrue(selected.LastSourceInputSnapshotDiagnostics!.SourceDriftDetected);
        CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
        Assert.AreEqual(time, File.GetLastWriteTimeUtc(path));
        AssertReviewUnchanged4582(context, store, prepared, writes, before);

        var reused = service.CompleteCompletionReviewWithCampaign(stamp, context.WorkspaceId,
            proposal, cash, computation,
            CharacterCreationCampaignExecutionContext.Capture(prepared.Authority,
                CharacterCreationCampaignPhase.Review));
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Conflict, reused.Outcome);
        Assert.IsNull(reused.Value);
        CollectionAssert.AreEqual(new[] { CharacterCreationCompletionReviewSchemas.SnapshotConflict },
            reused.Blockers.ToArray());
        AssertReviewUnchanged4582(context, store, prepared, writes, before);

        // Only a new calculation and fresh scope may proceed after restoration.
        // Successful publication also proves exceptional exit restored ambient state.
        var freshComputation = Success425(service.PrepareCompletionReviewWithCampaign(stamp,
            context.WorkspaceId, proposal, cash,
            CharacterCreationCampaignExecutionContext.Capture(prepared.Authority,
                CharacterCreationCampaignPhase.Review)));
        var review = Success425(service.CompleteCompletionReviewWithCampaign(stamp,
            context.WorkspaceId, proposal, cash, freshComputation,
            CharacterCreationCampaignExecutionContext.Capture(prepared.Authority,
                CharacterCreationCampaignPhase.Review)));
        Assert.AreEqual(prepared.Command.ProjectionDigest, review.Projection.ProjectionDigest);
        Assert.IsFalse(selected.LastSourceInputSnapshotDiagnostics!.SourceDriftDetected);
        AssertReviewUnchanged4582(context, store, prepared, writes, before);
    }

    private sealed class FreshSourceReadProbe4671
    {
        internal bool SuppressNestedReuse;
        internal int Scopes;
        internal Action<ICharacterSourceDataResolver, string>? AfterContext;
    }

    private static ICharacterSourceDataResolverOperationScope WrapFreshSourceReads4671(
        ICharacterSourceDataResolver inner, FreshSourceReadProbe4671 probe, bool exposeFactory = true)
        => exposeFactory && inner is ICharacterSourceDataResolverOperationScopeFactory
            ? new FreshSourceReadFactory4671(inner, probe)
            : new FreshSourceReadScope4671(inner, probe);

    // Both paths retain the real resolver, capture and outer request scope. The
    // control only hides the nested factory; no context/domain result is mocked.
    private class FreshSourceReadScope4671(ICharacterSourceDataResolver inner, FreshSourceReadProbe4671 probe)
        : ICharacterSourceDataResolverOperationScope, ICharacterCreationRuleSourceCapture
    {
        protected ICharacterSourceDataResolver Inner => inner;
        protected FreshSourceReadProbe4671 Probe => probe;
        public bool UsesNativeFocusCapture1339 => inner.UsesNativeFocusCapture1339;
        public ICharacterSourceDataContext? TryCreateContext(string xml)
        {
            var context = inner.TryCreateContext(xml);
            if (context is not null && probe.AfterContext is { } hook)
            {
                probe.AfterContext = null;
                hook(inner, xml);
            }
            return context;
        }
        public ICharacterSourceDataResolver? ForCreationSourceExecution(string? schema)
        {
            var selected = inner.ForCreationSourceExecution(schema);
            return selected is null ? null : ReferenceEquals(selected, inner) ? this
                : WrapFreshSourceReads4671(selected, probe, this is ICharacterSourceDataResolverOperationScopeFactory);
        }
        public bool TryCaptureRuleSources(string xml, out CharacterCreationRuleSourceCapture? capture)
            => ((ICharacterCreationRuleSourceCapture)inner).TryCaptureRuleSources(xml, out capture);
        public bool TryCaptureVehicleCompletionRuleSources(string xml, out CharacterCreationRuleSourceCapture? capture)
            => ((ICharacterCreationRuleSourceCapture)inner).TryCaptureVehicleCompletionRuleSources(xml, out capture);
        public bool TryCaptureSourcebookRuleSources(string xml, out CharacterCreationRuleSourceCapture? capture)
            => ((ICharacterCreationRuleSourceCapture)inner).TryCaptureSourcebookRuleSources(xml, out capture);
        public bool TryCaptureChummer5aRuleSources(string xml, out CharacterCreationRuleSourceCapture? capture,
            out IReadOnlyList<RulePackResolutionDiagnostic> diagnostics)
            => ((ICharacterCreationRuleSourceCapture)inner).TryCaptureChummer5aRuleSources(xml, out capture, out diagnostics);
        public bool TryCaptureChummer5aRuleSources(string xml, string profile, out CharacterCreationRuleSourceCapture? capture,
            out IReadOnlyList<RulePackResolutionDiagnostic> diagnostics)
            => ((ICharacterCreationRuleSourceCapture)inner).TryCaptureChummer5aRuleSources(xml, profile, out capture, out diagnostics);
        public void Dispose() => (inner as IDisposable)?.Dispose();
    }

    private sealed class FreshSourceReadFactory4671(ICharacterSourceDataResolver inner, FreshSourceReadProbe4671 probe)
        : FreshSourceReadScope4671(inner, probe), ICharacterSourceDataResolverOperationScopeFactory
    {
        public ICharacterSourceDataResolverOperationScope CreateOperationScope()
        {
            var scope = ((ICharacterSourceDataResolverOperationScopeFactory)Inner).CreateOperationScope();
            Probe.Scopes++;
            return WrapFreshSourceReads4671(scope, Probe, exposeFactory: !Probe.SuppressNestedReuse);
        }
    }
}
