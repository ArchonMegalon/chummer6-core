using System;
using System.Collections.Generic;
using Chummer.Application.Characters;
using Chummer.Application.Content;
using Chummer.Application.Owners;
using Chummer.Application.Session;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Content;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Session;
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

    private static SessionPlayAuthority Authority() => new(
        new(OwnerScope.LocalSingleUser.NormalizedValue, new("runner", "1", "sr5", "runtime-1"), "source", "authority"),
        [], null!, false, [], []);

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
