# Ordinary autonomous Maneuvering

This operation consumes `DRONE_MANEUVER_BASIS_AUTHORITY.md`; it does not change
that read-only query into roll authority. The basis remains conditional.

The supported Play test is an aware autonomous stock drone, an understood command,
uncontested control and clear conditions, outside initiative. The player supplies
the GM's positive base threshold and terrain. Core supplies Pilot, the specific
model-matched Maneuvering rating and Handling from the retained source context.
For the local route, a saved, equipped, drone-local copy is eligible. The player explicitly runs
that copy alone for this test and stops all other local programs. One program
fits the ordinary ceiling of Pilot / 2, rounded up; its rating cannot exceed Pilot
(SR5 pp. 269–270). Installation and equipping must already be present in the saved
character; this Play operation does neither. The current Before Run equipment
surface does not expose a toggle for the imported local Maneuvering fixture.

For shared Maneuvering, select the exact equipped copy under the saved RCC and
set `RunLocallyAlone = false`. The owned drone must be the selected drone in the
committed RCC setup, connected there, with that exact model-matched Maneuvering
copy in its running roster and no local programs running. Core reruns the whole
existing RCC configuration quote against current retained sources and compares
the saved parent, quote, state digest and action receipt. Sharing allocation and
program capacity come from that setup; neither installed gear nor program slots
alone grant sharing. Equipped local gear remains owned and installed: equipped
does not assert running. The local Pilot rating cap is not applied to the RCC
copy (SR5 pp. 267, 269–270; see `RCC_CONFIGURATION_AUTHORITY.md`).

The read service obtains its catalog from the equipment service and checks the
actual durable Play projection. It binds the saved owner, workspace, incarnation,
slot, revisions, document/auxiliary digests, source fingerprints and Play cursor.
Shared review also includes the exact `RccConfiguration` state. Confirmation
repeats that read and requires the same result. Android consumes the
review before awaiting confirmation. Cancel discards it without a request or roll.

The random d6 API and durable local note request/recovery transaction are the same
ones used by autonomous drone attacks. The note records the selected identities,
source quote digest, explicit scene and running declaration, dice, hits, limited
hits, threshold, success/failure and glitch. Recovery reopens the original note;
it does not roll again. The operation changes the ordinary saved Play ledger, not
the character's funds, ammunition, position or condition monitors. Failure and
glitch consequences still require GM resolution.
Shared notes also identify the console, setup operation/event/digest, configuration
quote and sharing/noise allocation. Confirmation must compare the complete review,
including the cursor and setup, before rolling; recovery never generates new dice.

The generic action-budget service currently provides SR6 major/minor budgets;
those are not SR5 combat authority. An active initiative score, including zero,
blocks this scope. The separately selected End Encounter clears active tracking;
history remains. Mechanical effects, elemental effects and unresolved effect
annotations also block it, without introducing a second effect evaluator.
A committed connection involving this drone still blocks local use, preserving
local/shared exclusion. Speed/chases, opposition, crash/control recovery, damaged
drones, modified/ambiguous Handling and unaccounted source effects retain their
explicit unavailable reasons.
