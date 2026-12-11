using System;
using Chummer.Application.Characters;
using Chummer.Application.Content;
using Chummer.Application.Owners;
using Chummer.Application.Session;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Content;
using Chummer.Contracts.Session;
using Chummer.Contracts.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class SessionPlayInitialConditionDiagnosticTests
{
    [TestMethod]
    public void Missing_counters_get_reimport_guidance_without_inventing_damage()
    {
        foreach (var counters in new[] { "", "<physicalcmfilled>2</physicalcmfilled>", "<stuncmfilled>2</stuncmfilled>" })
            Assert.AreEqual("session-initial-condition-counters-missing", Initial(counters));
    }

    [TestMethod]
    public void Invalid_present_counters_keep_their_specific_failures()
    {
        Assert.AreEqual("invalid-source-integer", Initial("<physicalcmfilled>x</physicalcmfilled><stuncmfilled>2</stuncmfilled>"));
        Assert.AreEqual("condition-damage-invalid", Initial("<physicalcmfilled>-1</physicalcmfilled><stuncmfilled>2</stuncmfilled>"));
        Assert.AreEqual("ambiguous-source-field", Initial("<physicalcmfilled>1</physicalcmfilled><physicalcmfilled>2</physicalcmfilled><stuncmfilled>2</stuncmfilled>"));
        Assert.AreEqual("session-initial-saved-source-required", Initial("", savedRevision: 0));
    }

    [TestMethod]
    public void Explicit_counters_and_existing_AI_bypasses_reach_runtime_validation()
    {
        foreach (var counters in new[] {
            "<physicalcmfilled>0</physicalcmfilled><stuncmfilled>0</stuncmfilled>",
            "<physicalcmfilled>4</physicalcmfilled><stuncmfilled>2</stuncmfilled>",
            "<ai>true</ai>", "<depenabled>true</depenabled>" })
            Assert.AreEqual("reached-runtime", Initial(counters));
    }

    private static string Initial(string counters, long savedRevision = 1)
    {
        var saved = new WorkspaceStoredDocument(new("condition-diagnostic"),
            new WorkspaceDocument("<character><gameedition>SR5</gameedition><created>true</created>" + counters + "</character>", "sr5"),
            1, savedRevision, DateTimeOffset.UnixEpoch);
        string original = saved.Document.Content;
        var resolver = new WorkspaceSessionPlayAuthorityResolver(null!, new StopAtRuntime(), null!, null!, new Observation(saved));
        try
        {
            resolver.ResolveInitialWithOwnerLease(null!, new(OwnerScope.LocalSingleUser, "test", 0), null!, saved.Id.Value);
            Assert.Fail("The boundary fixture must not claim a complete rules projection.");
            return "unexpected-success";
        }
        catch (SessionPlayException error) { return error.Failure.Code; }
        catch (RuntimeReached) { return "reached-runtime"; }
        finally { Assert.AreEqual(original, saved.Document.Content); }
    }

    private sealed class RuntimeReached : Exception { }
    private sealed class StopAtRuntime : IActiveRuntimeStatusService
    {
        public ActiveRuntimeStatusProjection? GetActiveProfileStatus(OwnerScope owner, string? rulesetId = null)
            => throw new RuntimeReached();
    }

    private sealed class Observation(WorkspaceStoredDocument saved) : ISessionPlayWorkspaceAuthoritySource
    {
        public SessionPlayAuthority Read(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
            IOwnerContextLease lease, string id,
            Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, SessionPlayAuthority> project)
            => project(saved, null!, "test-environment");
        public SessionPlayAuthority ReadInitial(IOwnerContextLeaseAccessor owners, OwnerContextStamp expected,
            IOwnerContextLease lease, string id,
            Func<WorkspaceStoredDocument, ICharacterSourceDataResolver, string?, CharacterCurrentRuleEnvironmentContext?, SessionPlayAuthority> project)
            => project(saved, null!, "test-environment", null);
    }
}
