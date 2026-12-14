using System;
using System.Collections.Generic;
using Chummer.Application.Characters;
using Chummer.Application.Content;
using Chummer.Application.Owners;
using Chummer.Application.Session;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Content;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Session;
using Chummer.Contracts.Trackers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class SessionPlayOperationRuntimeTests
{
    [TestMethod]
    public void Reused_projection_rechecks_active_and_selected_runtime()
    {
        var runtime = new Runtime();
        var profiles = new Profiles();
        var resolver = new WorkspaceSessionPlayAuthorityResolver(null!, runtime, profiles, null!, new SnapshotSource());
        using var operation = resolver.BeginOperationWithOwnerLease1139(null!,
            new(OwnerScope.LocalSingleUser, "test", 0), null!, "runner")!;
        Assert.AreEqual("runtime-1", operation.Resolve().Binding.Version.RuntimeFingerprint);
        runtime.Fingerprint = "runtime-2";
        Assert.ThrowsExactly<SessionPlayException>(() => operation.Resolve());
        runtime.Fingerprint = "runtime-1";
        profiles.Selected = new("runner", "profile", "sr5", "different-runtime", default);
        Assert.ThrowsExactly<SessionPlayException>(() => operation.Resolve());
        profiles.Selected = null;
        runtime.Fingerprint = null;
        Assert.ThrowsExactly<SessionPlayException>(() => operation.Resolve());
    }

    [TestMethod]
    public void Existing_authority_sources_keep_their_original_operation_API()
    {
        var source = new LegacySource();
        var resolver = new WorkspaceSessionPlayAuthorityResolver(null!, new Runtime(), new Profiles(), null!, source);
        using var operation = resolver.BeginOperationWithOwnerLease1139(null!,
            new(OwnerScope.LocalSingleUser, "test", 0), null!, "runner");
        Assert.IsNotNull(operation);
        Assert.AreEqual(1, source.Starts);
    }

    [TestMethod]
    public void Dashboard_reuses_offer_history_and_refreshes_each_projection()
    {
        var initial = SessionPlayMagicUpgrade5311.Rebind(Authority() with {
            Trackers = [new("physical", TrackerCategories.Condition, "Physical", 0, 0, 10, []),
                new("stun", TrackerCategories.Condition, "Stun", 0, 0, 10, [])],
            Derived = new CharacterSheetDerivedSection([], [],
                new(8, 1, 1, 4, 4, 0, 0, 0, 0, true, "Physical", "Physical"), 6, 4, 4, 4, 6m, null),
            StandardWoundRules = true
        });
        var source = new ProjectionAuthority(initial);
        var store = new ProjectionStore();
        var service = new DurableSessionPlayService(store, source);

        var first = service.GetCharacterProjection(OwnerScope.LocalSingleUser, "runner");
        Assert.IsNull(first.Failure);
        Assert.IsNotNull(first.Payload);
        Assert.IsNull(first.Payload.MagicUpgrade);
        Assert.IsTrue(store.TrailingFocusHistoryReads <= 1, "Offers must share their history observation.");
        var firstReads = store.FocusHistoryReads;

        var sustaining = new SessionPlaySustainingAuthority("", [], [], 0, false, [], new(8, [], 8, 8));
        sustaining = sustaining with { Digest = SessionPlayEncoding.Digest(sustaining) };
        source.Current = SessionPlayMagicUpgrade5311.Rebind(initial with { SustainingAuthority = sustaining });
        var second = service.GetCharacterProjection(OwnerScope.LocalSingleUser, "runner");
        Assert.IsNull(second.Failure);
        Assert.IsNotNull(second.Payload);
        Assert.AreEqual(first.Payload.OverlayId, second.Payload.OverlayId);
        Assert.AreEqual(sustaining, second.Payload.MagicUpgrade?.Sustaining);
        Assert.IsTrue(store.FocusHistoryReads > firstReads, "A new projection must read history again.");
        Assert.IsTrue(store.TrailingFocusHistoryReads <= 1, "Offers must share their history observation.");

        source.Current = source.Current with { Binding = source.Current.Binding with { AuthorityDigest = "invalid" } };
        var refused = service.GetCharacterProjection(OwnerScope.LocalSingleUser, "runner");
        Assert.AreEqual("authority-digest-invalid", refused.Failure?.Code);
        Assert.IsNull(refused.Payload);
    }

    private static SessionPlayAuthority Authority() => new(
        new(OwnerScope.LocalSingleUser.NormalizedValue, new("runner", "1", "sr5", "runtime-1"), "source", "authority"),
        [], null!, false, [], []);

    private sealed class ProjectionAuthority(SessionPlayAuthority current) : ISessionPlayAuthorityResolver
    {
        public SessionPlayAuthority Current = current;
        public SessionPlayAuthority Resolve(OwnerScope owner, string characterId) => Current;
    }

    private sealed class ProjectionStore : ISessionPlayStore, ISessionPlayTransaction
    {
        private SessionPlayOrigin? origin;
        public int FocusHistoryReads { get; private set; }
        public int TrailingFocusHistoryReads { get; private set; }
        public T Execute<T>(OwnerScope owner, string characterId, Func<ISessionPlayTransaction, T> action)
        {
            TrailingFocusHistoryReads = 0;
            return action(this);
        }

        // Count only the final uninterrupted focus-history reads. Admission and replay
        // can read history independently without fixing their total read counts here.
        private T OtherRead<T>(T value)
        {
            TrailingFocusHistoryReads = 0;
            return value;
        }
        public SessionPlayOrigin? ReadOrigin() => OtherRead(origin);
        public IReadOnlyList<SessionPlayStoredOperation> ReadOperations()
            => OtherRead<IReadOnlyList<SessionPlayStoredOperation>>([]);
        public IReadOnlyList<SessionCalendarContinuation> ReadCalendarContinuations()
            => OtherRead<IReadOnlyList<SessionCalendarContinuation>>([]);
        public IReadOnlyList<SessionConditionTransferStored> ReadConditionTransfers()
            => OtherRead<IReadOnlyList<SessionConditionTransferStored>>([]);
        public IReadOnlyList<SessionNaturalRecoveryStored> ReadNaturalRecoveries()
            => OtherRead<IReadOnlyList<SessionNaturalRecoveryStored>>([]);
        public IReadOnlyList<SessionFocusContinuationStored7490> ReadFocusContinuations7490()
        {
            FocusHistoryReads++;
            TrailingFocusHistoryReads++;
            return [];
        }
        public void CreateOrigin(SessionPlayOrigin value) => origin = value;
        public SessionPlayStoredOperation Prepare(SessionPlayOperation intent) => throw new NotSupportedException();
        public void Complete(SessionPlayStoredOperation operation, SessionPlayOperationResult result)
            => throw new NotSupportedException();
    }

    private sealed class Runtime : IActiveRuntimeStatusService
    {
        public string? Fingerprint = "runtime-1";
        public ActiveRuntimeStatusProjection? GetActiveProfileStatus(OwnerScope owner, string? rulesetId = null)
            => Fingerprint is null ? null : new("profile", "Profile", "sr5", Fingerprint, "installed");
    }

    private sealed class Profiles : ISessionProfileSelectionStore
    {
        public SessionProfileBinding? Selected;
        public SessionProfileBinding? Get(OwnerScope owner, string characterId) => Selected;
        public IReadOnlyList<SessionProfileBinding> List(OwnerScope owner) => [];
        public SessionProfileBinding Upsert(OwnerScope owner, SessionProfileBinding binding) => throw new NotSupportedException();
    }

    private class LegacySource : ISessionPlayWorkspaceAuthoritySource
    {
        public int Starts;
        public ISessionPlayOperationAuthority1139? BeginOperation1139(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
            IOwnerContextLease lease, string characterId,
            Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project)
        { Starts++; return new Operation(Authority); }
        public SessionPlayAuthority Read(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected, IOwnerContextLease lease,
            string characterId, Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, SessionPlayAuthority> project)
            => throw new NotSupportedException();
    }

    private sealed class SnapshotSource : LegacySource, ISessionPlayWorkspaceAuthoritySource
    {
        public ISessionPlayOperationAuthority1139? BeginOperation1139(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
            IOwnerContextLease lease, string characterId,
            Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project,
            Action<SessionPlayAuthority> validateRuntime)
        {
            var value = Authority();
            return new Operation(() => { validateRuntime(value); return value; });
        }
    }

    private sealed class Operation(Func<SessionPlayAuthority> resolve) : ISessionPlayOperationAuthority1139
    {
        public SessionPlayAuthority Resolve() => resolve();
        public void Dispose() { }
    }
}
