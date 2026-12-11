using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Infrastructure.Workspaces;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Owners3659 = Chummer.Tests.CharacterCreationAttributesServiceTests.AllocationOwners;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    public void Composite_creation_observation_exposes_detached_receipt_history_without_transferring_its_proof()
    {
        using var context = PricingContext747(savedMagic: false);
        var owners = new Owners3659();
        var store = FileWorkspaceStore.CreateWithRetainedRuleSources(context.Directory, context.Queries);
        var first = PrepareDraft550(context, store, owners);
        Success425(DraftService550(context, store, owners).ApplyDraftWithCampaign(owners.Capture(), first.Command,
            CharacterCreationCampaignExecutionContext.Capture(first.Authority, CharacterCreationCampaignPhase.Apply)));
        var read = store.Get(context.WorkspaceId);
        Assert.IsTrue(read.Success, read.Error);
        var observed = read.Value!;
        var proof = observed.CreationReceiptHistory3659;
        Assert.IsNotNull(proof);
        Assert.IsNull(observed.Document.AuxiliaryState.CharacterCreationFinalizationArchive);

        Assert.IsTrue(CharacterCreationFinalizationReceiptLedgerIntegrity.TryReadReceiptHistory(
            observed, out var history, out long revision));
        Assert.AreEqual(observed.ContentRevision, revision);
        Assert.AreEqual(JsonSerializer.Serialize(observed.Document.AuxiliaryState), JsonSerializer.Serialize(history));
        Assert.AreNotSame(observed.Document.AuxiliaryState, history);
        Assert.IsTrue(proof.TryRead(observed, out var second, out long secondRevision));
        Assert.AreEqual(revision, secondRevision);
        Assert.AreEqual(JsonSerializer.Serialize(history), JsonSerializer.Serialize(second));
        Assert.AreNotSame(history, second);
        Assert.AreNotSame(history.CharacterCreationCompletionDrafts, second.CharacterCreationCompletionDrafts);

        // Reading receipts neither consumes nor widens the separate composite proof.
        Assert.IsTrue(proof.TryReadComposite(observed, out _, out _, out var observationOwner));
        Assert.IsFalse(string.IsNullOrWhiteSpace(observationOwner));
        Assert.IsNull(observed.CopyDataOnly().CreationReceiptHistory3659);
        Assert.IsNull((observed with { }).CreationReceiptHistory3659);
        Assert.IsFalse(proof.TryRead(observed with { ContentRevision = observed.ContentRevision + 1 },
            out _, out _));
    }
}
