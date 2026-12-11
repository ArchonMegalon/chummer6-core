# SR5 Before Run contact preparation

Core source packet based on `f6d99683766961185329253eaa3eac15a0ab67ec`.
Android inspected at `8f950f903f4541cd00d9e7a88bd3f1dd0e3ad018`; no Android files changed.

## Identity and lifecycle

`Sr5TableWizardSession` and `Sr5TableWizardTransactionJournal` track reviewed
actions, not an upcoming run. `RunnerSessionSr5TableWizardPhoneAuthority` binds
the saved owner/workspace/revision for Edge and direct weapon operations. Local
Play's `SessionPlayOrigin.OverlayId` belongs to the durable play overlay and is
not After Run's run identity. Neither is reused as a fabricated run ID.

The existing After Run identity is the caller-owned logical reward ID:
`Sr5AfterRunRewardPhoneModel` currently creates `RewardId` in its constructor,
and `Sr5AfterRunGuidedIntake.IdentityFor` uses the recorded receipt's `RewardId`
as `CharacterAfterRunSettlementIdentity.RunId`. This is a local manual-run
identity, not campaign/server/GM authorization. No existing Core preparation
operation selects contacts; contact maintenance changes individual records,
loadouts select equipment, and sustained spells/RCC preparation have other semantics.

This packet extends that existing reward lifecycle earlier. The first confirmed
contact plan retains the *same* logical `RewardId` for Before Run and After Run.
While it is pending, Core rejects switching to another run or recording an
unrelated reward. Recording that ID through the existing Award or NoAward path
completes the plan. A later confirmed plan can then use the next reward identity.
Clear removes all contacts but keeps the pending run; canceling an uncommitted
review writes nothing. Completed selections remain in wizard receipts.

## Caller contract and required Android work

1. Expose `IWorkspaceWizardMutationCapability.ReadWizardRunContacts` through the
   owner-bound Presentation/client adapter. Supply the original owner stamp,
   service-held owner lease, saved workspace ID and revision. `WorkspaceService`
   and `FileWorkspaceStore` implement the production read; unsupported stores
   reject it. Do not pass an arbitrary snapshot as current authority.
2. Read `CharacterRunContactsSnapshot`. Show available contacts, the entire
   current selection, and unavailable retained selected IDs for explicit removal.
   A completed plan is history, not the next run's default selection. Contacts
   without unique stable IDs, enemies and pets are not selectable. No IDs are
   repaired or inferred from names. Linked contacts may be selected because this
   is intent only; their ratings and relation data are never edited.
3. Keep the pending `Plan.RewardId`. If there is no pending plan, use the logical
   reward identity that the run/reward flow will retain, generated once and kept
   through review/recovery. Submit `WorkspaceWizardRequest` with a fresh operation
   ID and `WorkspaceRunContacts(RewardId, ExpectedRewardId, ExpectedContactIds,
   ContactIds)`. The last argument replaces the entire set, including `[]` for
   explicit clear. Expected values come from the read, including completed-plan
   values when starting the next run. Do not manufacture a separate selection,
   overlay, proposal or table-session run ID.
4. `PreviewWizardMutation` returns an uncommitted command and `RunContacts`
   review: exact before/after, all selected contacts and removals. Display that
   complete review. On one explicit confirmation, journal the unchanged complete
   command and call `CommitWizardMutation` once. Preserve owner/selection/page
   fences and the existing workspace activation gate. For a lost response use
   `LookupWizardMutation` with the original request, then the existing retry
   policy; never mint a replacement operation. Refresh and read the saved result.
5. In `Sr5TableWizardPage.AddBeforeRunContactsRoute` (the current row opens
   `CareerContactsPage`), add the separate selection workflow; retain contact
   maintenance separately. Enable `before-run-contacts` in
   `Sr5CareerRunCapabilityCatalog` only after the real guarded read succeeds and
   the complete caller lifecycle is wired. The existing typed transaction journal
   is Edge/weapon-specific: extend its closed validation or provide a dedicated
   durable intent using the same owner/revision/recovery boundaries. Simply
   navigating to Contacts or changing the availability label does not implement it.
6. Update `Sr5AfterRunRewardPhoneModel`/its coordinator entry read to reuse the
   pending Core plan's `RewardId`, rather than the constructor's new GUID. This
   applies to both Award and NoAward, with pending reward-command recovery taking
   precedence. A new `OperationId` remains specific to the reward command. The
   existing guided settlement then receives the same `RunId` without changes to
   its identity derivation. Until this prerequisite is complete, keep the Android
   contact-selection capability unavailable.

## Storage, authority and portability

`WorkspaceDocumentAuxiliaryState.RunContactPlan` stores only the reward identity
and exact selected contact IDs. The typed wizard receipt carries the resulting
plan, and auxiliary validation requires the current plan to match the latest
such receipt. Generic workspace mutation cannot replace it. Existing wizard
publication owns the owner lease, slot/full-record/source/runtime binding,
revision, current-rule readmission, atomic write and original-operation lookup.
Selection changes leave the character payload byte-for-byte unchanged, including
contact ratings, source/amend elements, balances and unknown content.

Android's `AndroidWorkspaceContinuationRoamingSync` uses
`WorkspaceContinuationExportService` or the retained rule-environment closure;
those carry the full `WorkspaceDocument.State.AuxiliaryState`. This is the
portable state used by the Windows amendment roundtrip. A plain XML export or
`WorkspacePayloadEnvelope` alone does not carry auxiliary state and is not proof
of this feature's portability. Consumers need the updated Core contract, including
the optional receipt field; old receipt digests remain unchanged when it is null.

## Verification

`FileWorkspaceStoreAppliedAmend9976Tests.RunContacts.cs` extends the existing
retained-amend fixture and `Chummer.CreationBootstrap.Tests.csproj`. Its three
tests cover A+B, cancel, removal, clear, fresh store reopen, retry, portable
closure and authored amendment preservation, stale revision/selection/owner,
foreign contacts, cross-run rejection and same-identity NoAward completion.
Use the established `CHUMMER_AMEND9967_FIXTURE` and
`CHUMMER_AMEND9976_BASE_SOURCES` inputs and filter `FullyQualifiedName~RunContacts2016`.
These integration tests require the controller's compiler slot and are not
represented as executed by source inspection or the small projection probe.
Native Android and native Windows acceptance remain separate prerequisites.
