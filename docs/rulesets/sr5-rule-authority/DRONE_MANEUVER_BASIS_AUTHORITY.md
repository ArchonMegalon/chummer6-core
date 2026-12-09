# Owned autonomous drone Handling test basis

Policy: `sr5-owned-drone-handling-199-201-269/v1`.

Authority inspected locally: *Shadowrun Fifth Edition Core Rulebook*, SHA-256
`b6769553a7348286e6396b49e364960c71bba5436412b88c5672e4f522ad52d5`.
Printed pages below correspond to PDF page number + 2. No book pages or extracted
book text belong in this change.

- Printed p. 199: an ordinary Vehicle Test uses the vehicle skill and Reaction,
  with Handling as its limit and a GM-determined task threshold. For a vehicle
  without an active metahuman pilot, Pilot replaces Reaction and mental
  attributes. Ordinary everyday driving generally does not require a test.
  Handling and Speed describe different emphases; Speed is not an interchangeable
  player-selected bonus to this Handling test.
- Printed p. 201: terrain adds 0, 1, 2 or 4 to the threshold for open, light,
  restricted or tight terrain. Visibility/light, surprise, damage and AR/VR have
  additional rules. This first quotation does not calculate those effects.
- Printed p. 265: autonomous control can be overridden by other control modes.
  A saved Pilot value does not establish that autonomous control is currently active.
- Printed pp. 269–270: Maneuvering substitutes for the vehicle skill for its
  specific drone model. Program residency, available slots, active programs and
  model applicability are separate questions. Novel commands can require a
  separate Pilot comprehension test.
- Printed pp. 267, 270: RCC sharing requires the applicable connection and
  sharing allocation; simultaneous local/shared use is constrained. Owning a
  compatible RCC-held copy does not establish permission to use it now.

The supported conditional basis is therefore **Pilot + matching Maneuvering
[Handling], against GM base threshold + terrain modifier**. An example is an
undamaged autonomous drone avoiding an obstacle in clear conditions, with no
control override, an aware Pilot and an understood command. The GM chooses the
base difficulty. This is not a chase maneuver, Crash Test, control recovery,
remote-control test or jumped-in test.

`CharacterDroneManeuverBasisQuery` obtains the owned drone, the selected saved
local or RCC-held copy and the amended chassis row through one supplied Core
source context. It checks the existing SR5 selected-book/settings admission and
its settings/authority digests, rejects an explicit unsupported maneuver policy,
and rechecks the source inputs after reading them. The RCC policy is used only
as existing evidence that the SR5 book/settings were admitted; the maneuver
arithmetic is justified by the pages above, not by RCC configuration facts.

The first scope accepts an unambiguous single Handling value (or identical
paired values). It refuses unequal road-dependent values rather than choosing
a road regime, and refuses modified ratings, unreconciled modifications,
damage and additional chassis effects. Stock Rigger Interface reconciliation
uses the existing Core factory reader. Unknown/missing authority stays unavailable.

The review binds the character bytes, settings/source authority, owned drone and
program fingerprints, source-row receipt and explicit scene choices. This is a
read-only conditional basis, **not an owner/session authorization or roll quote**.
`CanRoll` and `CanUseSharedPrograms` are always false. There is no mutation,
randomness, action expenditure, purchase, setup confirmation or journal replay.

Before exposing an actual Play roll, a separate typed operation must bind the
current owner/workspace/incarnation/revisions and current Play cursor; validate
the committed local/shared configuration, connection, complete active rosters,
allocation and limits; account for scene/effect and action-budget rules; and use
the existing single-commit durable dice and uncertain-outcome recovery paths.
This source change does not add that operation or change the Android unavailable
path. Existing external-table Crash Tests retain their original scope.
