# Persisted SR5 RCC configuration

`ISessionRccConfigurationService` is registered by `AddDurableSessionPlay`. Its
`WorkspaceSessionRccConfigurationService` implementation exposes `Read`, `Apply`
and `Recover` with the current `OwnerContextStamp`. Read the play dashboard and
saved gear catalog, preview with `CharacterRccConfigurationQuery`, then submit
`SessionRccConfigurationCommand` with the selected console/drone/program/weapon
IDs, whole quoted parent, complete rosters, current play cursor and previous
configuration digest (null only for the first configuration of that console).
The preview remains a quotation, with no mutation or shared-roll authority.

The operation acquires the existing owner lease, file play-journal lock and
workspace operation lock in that order. While holding them it resolves the
current admitted retained environment, gear catalog and play authority, reruns
the existing RCC quotation, checks parent/cursor/previous state and validates
retained inputs again immediately before recording the result. No character XML
is rewritten. Complete accepted connections, allocation and programs live in the
existing durable play journal and appear at `Overlay.Play.RccConfiguration`.
The projection is omitted when absent, preserving historical replay digests.
A drone cannot be connected to two committed consoles. Rejecting a proposal
preserves all previous configurations and action receipts.

`Preparation` installs a complete autosoft-only configuration outside initiative.
It is rejected while this play overlay has an initiative score. Preparation is
an explicit caller-selected context, not proof that setup is free: the receipt
states that preparation actions are resolved outside initiative. It never
implicitly converts a live request into preparation. All selected programs must
fit the selected drone, as required by the existing quote. Other RCC programs and
the selected drone's local programs must be stopped in the submitted complete
configuration; this does not rewrite equipment flags or authorize shared rolls
for other connected drones.

`ManualAllocation` requires an existing configuration and changes only Sharing
and Noise Reduction. Each accepted change records one Simple `Change Device Mode`
action, attributed to the play actor and event ID. An unchanged selection is
rejected. Live connection, program-roster and selected-drone changes are blocked
with `rcc-live-roster-action-unavailable`. DNI/free-action mode is not implemented.
The existing SR5 play journal records actions but has no general SR5 action-phase
budget. These receipts therefore do not enforce turn exhaustion; the projection
explicitly reports `EnforcesTurnActionBudget = false`. The SR6 major/minor budget
service is not used to invent an SR5 cost model.

The original operation ID is idempotent: a repeat returns the exact stored
result, including after reopening. A changed payload cannot reuse the ID. An
interrupted original is recovered only through the typed `Recover`, which
revalidates its current parent under the same locks. A definitely stale pending
proposal gets a durable rejection and leaves the previous projection readable.
An uncertain storage/source failure remains pending for reconciliation. Generic
patch/sync paths cannot admit RCC events and generic pending-operation recovery
cannot bypass the typed validation. Completed receipts can be read without
reapplying the operation.

Rule authority is the same pinned local *Shadowrun Fifth Edition Core Rulebook*
used by the quotation, SHA-256
`b6769553a7348286e6396b49e364960c71bba5436412b88c5672e4f522ad52d5`.
Printed p. 267 establishes the sharing/noise split and Change Device Mode.
Printed p. 164 (PDF p. 166), inspected for this change, establishes manual Change
Device Mode as a Simple Action. Printed p. 163 distinguishes the DNI-linked Free
Action; that context is deliberately unavailable here. Printed pp. 269–270
cover program/connection constraints; p. 269's drone swapping statement does
not establish a complete action schedule for an arbitrary RCC/fleet transition.
The retained SR5 RCC policy and all existing source/effect blockers still apply.
No licensed source pages are included in this delta.

This is persisted local play configuration, not character-file writeback,
Windows synchronization, a shared attack pool, or native Android acceptance.
`CanUseSharedPrograms` remains false, and existing source-backed local drone
rolls remain unchanged. Current-environment admission, including the independent
frozen-autosoft selector and Purchases work, retains its existing authority.

The ordinary outside-initiative Maneuvering reader now consumes this committed
state for one specifically reviewed test; see `DRONE_MANEUVER_PLAY.md`. It verifies
the current complete configuration quote, exact selected/connected drone, equipped
model-matched running copy, stopped local roster and saved state/receipt identity.
The setup projection and basis query remain conditional, so their broad
`CanUseSharedPrograms` flags do not change. No setup replay, character writeback,
new event type or general shared-program permission is introduced.
