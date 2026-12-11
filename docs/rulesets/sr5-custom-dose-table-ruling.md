# SR5 custom-dose campaign ruling

This is a bounded **campaign-ruling** capability, not complete automatic SR5
pharmacology. It enables one unit of an exact, admitted Standard/Tank custom
recipe through the normal owner-bound wizard preview/commit service. It requires
an explicit positive duration, a confirmed Injection delivery ruling, a ruling
reference and acknowledgement of outstanding aftermath. No default duration is
supplied. Other recipes, grades, altered effects and deliveries are rejected.

The host's existing `AUTHORITY_FACTS.json` remains correct: the supplied catalog
and approved rule-fact registry do not provide complete custom-drug duration,
delivery, stacking, crash/comedown or addiction-test rules. No inspected source
establishes a RAW duration formula or permission to replace it with a particular
GM value. Consequently this mode records an explicit campaign decision; it must
not be described as a sourcebook-authorized GM exception or a fully resolved drug.
A client offering only automatic published rules must continue to refuse it.

## Checked evidence

All repository references in this table are pinned to base
`0ada76e0160a8eaf37f75dc888cbbb16718c0855`. The paths are links to the same
unchanged files in this checkout; `git show <base>:<path>` retrieves exact bytes.

| Fact used | Stable source | Limit of the claim |
| --- | --- | --- |
| Tank: BOD +2, CHA -2, WIL +1, High Pain Tolerance rating 3; addiction rating 6, threshold 2 | [drugcomponents.xml](../../Chummer/data/drugcomponents.xml), component `33ae6b1c-62f6-4824-967d-0e2b37c7d1b9`, CF p.190; blob `cce7d9b9d5fa27c365f55aa9df1a77f3ae5bbe87` | Recipe facts, not final character totals or an addiction test result. |
| Custom-drug onset baseline 9 seconds plus component Speed modifiers | [Drugs.cs](../../Chummer/Backend/Equipment/Drugs.cs), `_intSpeed`, `Speed`; blob `f8001749d7536922c75d5426e380d5279f67af5d` | Legacy compatibility evidence. This does not establish a missing duration or delivery rule. Only the checked zero-modifier Tank case is enabled. |
| One initial inventory unit from recipe acquisition | [CreateCustomDrug.cs](<../../Chummer/Forms/Creation Forms/CreateCustomDrug.cs>), `cmdOK_Click`, and [CharacterCustomDrugRules.cs](../../Chummer.Contracts/Characters/CharacterCustomDrugRules.cs), `RecipeDefinition` | Existing acquisition behavior; dose application consumes exactly one unit. |
| Exact recipe/grade/profile calculation and source admission | [CharacterCustomDrugRules.cs](../../Chummer.Contracts/Characters/CharacterCustomDrugRules.cs), `Quote`, and [CharacterCareerCustomDrugPurchaseTransaction.cs](../../Chummer.Application/Characters/CharacterCareerCustomDrugPurchaseTransaction.cs), `TryReadDoseRecipe` | The new profile reuses these owners; it does not reimplement recipe aggregation. Amended source bytes must still resolve to the checked effect signature. |
| Rule-fact registry has catalog imports, not complete lifecycle rules | [SR5_RULEFACT_REGISTRY.generated.json](../../.codex-studio/published/rule-authority/SR5_RULEFACT_REGISTRY.generated.json), `sr5.table_import.file.drugcomponents_xml` and its container entries | A table-import receipt is not a crash, duration or stacking rule. |

Duration and Injection delivery are explicitly recorded **campaign inputs**.
The 60-second value in the regression is a test GM decision, not a game rule.
There is no dice roller, inferred die result, fabricated damage result, or
automatic addiction resolution. `AdditionalCrashDamage == 0` describes the
component field only; it is never converted to `ResolvedNone`.

## Production protocol

1. Preview `WorkspaceDrugDoseInspect(target)` to obtain exact recipe evidence and
   the missing-choice/unsupported-recipe reason. Missing or disabled retained
   sources cannot fall back to an ambient catalog.
2. After an explicit campaign decision, preview the same inspect action with
   `Time` and `WorkspaceDrugDoseTableRuling`. `CanApply` is true only when the
   exact supported recipe, ruling, stock and current clock are valid.
3. Use the returned `ApplyRequest` unchanged. Ordinary
   `PreviewWizardMutation` returns the owner/source/revision-bound command;
   ordinary `CommitWizardMutation` confirms it. Both calls re-resolve the exact
   retained recipe. The request contains choices and a digest, never effect
   deltas or an admitted plan. Inspection itself never returns a commit command.
4. On uncertain outcome, retry/lookup that same request. Receipt lookup precedes
   stock and revision evaluation, so stock zero cannot hide a successful use.
5. Use `WorkspaceDrugDoseLifecycle.CreateTimeRequest` under the owner-bound read
   for explicit forward campaign time, then the same preview/commit service.
   Apply and clock identities in this profile are stable for owner, workspace,
   revision and exact choices. Changing a choice requires a new review.

The saved use and contributions survive reopen. Pending/Active/Expired follow the
saved clock, never wall time. The owner-bound retained Play path now applies the active CHA/WIL inputs to
source-resolved Charisma-linked Con and Negotiation pools and their Social limit. This is a bounded action
projection; the ordinary sheet attribute totals and other action pools stay
unchanged. The active social projection also resolves the selected High Pain
Tolerance definition, its complete grant limit and conflicts. A supported grant
feeds the existing condition-offset channel and current-track wound reducer for
these two skills only. A source or grant limitation is reported in typed
`DrugDoseSocialTolerance` evidence; it does not become an assumed zero effect.
Crash and addiction obligations remain visible after expiry in the typed review
and HTML sheet. No subsequent dose is allowed while they are outstanding. This
patch does not implement a way to discharge them or automated stacking.

The host must supply explicit campaign inputs, confirmation, the returned apply
request and saved-clock controls. The emitted ordinary467 inspector includes
that mutation route. No Android source, SDK, package recipe or release
configuration is changed here; a native consume-to-empty journey still needs
host integration acceptance.

## Regressions and verification scope

`FileWorkspaceStoreAppliedAmend9976Tests.DrugDose.cs` uses real recipe acquisition,
retained catalog admission and normal FileWorkspaceStore services. It covers
one initial unit, one saved use/zero stock, unchanged preview, stable inspection
retry, receipt replay, stale revision, changed ruling/digest, explicit clock
progression and reopened outstanding aftermath. A real Charmer recipe proves
confirmation cannot enable an unsupported recipe. It uses the repository's
existing pinned applied-amend fixture.

These service regressions are included in the repository test runner. The
private handoff records the selected tests actually executed in a bounded local
harness, including its prebuilt persistence dependency. The full repository
suite, product build, native/device acceptance and hosted checks were not run.

## Active Play calculation slice

The numeric input enters `CharacterSheetOwnerGraph.Channel` before the existing
custom/unique/precedence selector and `CharacterCreationEssenceRules1222.Native`
attribute calculation. It never adds a drug delta to a final dice pool. The
private calculation uses the original allocated Base/Karma, reconciled modifiers,
augmented cap and zero floor. Only the resulting Con/Negotiation skill rows and
Social limit replace the neutral Play projection. `ResolveSkills` computes the
pool, defaulting, specialization and sustaining basis again; zero effective
Charisma disables the test, as in native `Skill.PoolOtherAttribute`.

Additional frozen compatibility evidence (unchanged between
`0ada76e0160a8eaf37f75dc888cbbb16718c0855` and product base
`3ad00f815f54819af7cc176423ee3387d8144eba`):

| Rule | Frozen source and actual consumer |
| --- | --- |
| Drug attributes enter the augmented channel, rating 1, nonunique, `Custom=true` | `Chummer/Backend/Equipment/Drugs.cs`, `GenerateImprovement`; default rating in `Backend/Improvements/Improvement.cs`. Campaign activation supplies the enabled lifetime; inventory's disabled legacy rows do not. |
| Existing contributions are selected before rounding and the augmented cap | `Backend/Static/Managers/ImprovementManager.cs`, `AugmentedValueOf`; reusable Core `CharacterCareerReputationProjector.ResolvePhysicalChannel886` and `CharacterCreationEssenceRules1222.Native`. Custom drug contributions are a separate selector partition, not appended after selection. |
| Negative custom improvements can lower an attribute to zero | `Backend/Attributes/Attribute.Core.cs`, `AttributeModifiers` and `GetTotalValueCoreAsync`. This does not change allocated or unaugmented values. |
| A zero attribute gives zero skill dice, including specialization | `Backend/Skills/Skill.cs`, `PoolOtherAttribute`; the dose-specific call to Core `ResolveSkills` enables this guard without changing historical projections. |
| Social limit uses effective CHA/WIL and Essence | `Backend/Characters/Character.cs`, `LimitSocial`; the ordinary and dose projections share Core's extracted `SocialLimit` calculation. |

`WorkspaceSessionPlayAuthorityResolver.ResolveObserved5262` performs the new
projection only within its existing retained, owner-bound saved observation.
`CharacterSheetDerivedQuery.ProjectActiveDoseSocialPools` validates the lifecycle
against wizard receipts, requires the confirmed table profile, then re-reads the
post-consumption recipe (zero stock is valid) and compares its digest, catalog,
rules and settings evidence to the saved admission. A changed recipe/source
fails closed. Synthetic/legacy plans without table evidence stay review-only.
The complete owner graph still rejects existing Drug improvements; a legacy
modifier cannot be counted a second time. No XML, advancement allocation, stock,
clock, or receipt is written during projection.

The returned sheet authority digest includes the owner, workspace revision,
retained environment, saved lifecycle and calculated slice. Sustaining replay
receives the same recalculated raw skill basis. `SessionPlayReducer` uses the
action-scoped tolerance condition against the current Physical/Stun values, and
the existing sustaining recalculation uses that same wound modifier before
flooring each ordinary or specialized pool. Raw condition, other skill wounds and
defense remain outside this bounded dose projection. Old authorities without
this evidence retain their wounded-pool guard. Expiry is `[StartsAtSeconds, ExpiresAtSeconds)` on the saved campaign clock.
An existing journal retains its version binding; this change does not bypass
stale-origin checks or rewrite past rolls when campaign time changes.

Production consumer inspection used the emitted ordinary467 owner sources:
`android/.../Native/Sr5LocalPlayPanel.cs` renders `play.Derived.Skills` and its
specializations; those existing identities and selectors are unchanged. The
separate `RunnerSessionSr5TableWizardPhoneAuthority.LoadAsync` /
`Sr5TableWizardProjector.Project` route offers Edge and ammunition-only actions;
it has no skill-effect/rules input. This patch does not change those transactions
or claim their counts are drug-modified. Native APK rendering was not executed.

### Exact supported test case

The production retained-source fixture has natural CHA 3, WIL 3, Essence 6,
Con 2 and Negotiation 4. Its explicitly confirmed TEST campaign dose starts at
109 and expires at 169; 60 seconds is a test ruling, not published duration.

| Saved phase | Con | Negotiation | Social limit |
| --- | ---: | ---: | ---: |
| Before / inspection only / pending (100) | 5 | 7 | 5 |
| Active (109) | 3 | 5 | 4 |
| Expired (169) | 5 | 7 | 5 |

`FileWorkspaceStoreAppliedAmend9976Tests.DrugDosePlay.cs` exercises ordinary
preview/commit, the real `WorkspaceSessionPlaySource`, owner-leased Play reads,
reducer replay, file-store reopens, an unaffected second runner, unchanged saved
allocations, and zero stock. It also checks independently expected injury values,
owned tolerance, selected-source limits, expiry, unsupported-source withholding,
and the zero-effective-Charisma case (Con 3 before, 0 active; not a blind subtraction to 1).
Use the normal test runner with a `DrugDose` test-name filter; the private worker
handoff records the separate bounded local harness and its actual results.

### Active tolerance source boundary

The selected `qualities.xml` definition, not the review label, owns the effect.
Stock SR5 p.74 quality `b7866fb4-3747-4caf-9240-69cbdd79ce78` has a three-level
limit and `<conditionmonitor><thresholdoffset>1</thresholdoffset></conditionmonitor>`.
Its source blob at the patch base is `63c0ef316dbf236a39c13ff2a78a049bc67ed465`.
The checked-in custom-data quality amendments contain no replacement for that ID
or its threshold offset. The calculation still reads and rechecks the actual
retained selected-source receipt, including catalog/custom/profile/policy digests.

The existing stock mechanisms are:

- `Backend/Equipment/Drugs.cs:GenerateImprovement` resolves `qualities.xml`,
  creates one ordinary Quality instance per requested rating, and calls
  `RequirementsMet` for each one. Failure throws before installing the drug's
  custom attribute improvements. Blob `f8001749d7536922c75d5426e380d5279f67af5d`.
- `Backend/Static/SelectionShared.cs:RequirementsMetCoreAsync` counts existing
  matching quality instances against the limit and evaluates forbidden owners.
  Blob `cadf47b6a09f0f86f6f01839b78b5ffa3e569880`.
- `Backend/Improvements/AddImprovementCollection.cs:CONDITIONMONITOR` maps
  `thresholdoffset` to `CMThresholdOffset`. Blob
  `50be3efb5b376411d8a2768e6920e863a2b53094`.
- `Backend/Characters/Character.cs` supplies the offset/wound semantics already
  extracted by `CharacterSheetOwnerGraph.Condition` and
  `CharacterSheetConditionValues.WithDamage`. Blob
  `6824f35ad963d2e3156443a3b2495935efc8d728`.

`DoseSocialTolerance` uses those existing channels, including normal
unique/precedence selection, other personal offsets, shared offsets, ignored
tracks and per-track rounding. The ephemeral Quality contribution is not a custom
Drug attribute improvement. The ordinary Career source serializer now retains a
single literal `conditionmonitor/thresholdoffset` bonus; this closes the retained
quality-removal comparison that previously rejected an otherwise supported
personal High Pain Tolerance owner. The exact stock forbidden shape is recognized
only for retained owned-quality serialization; the original requirement XML is
preserved. The acquisition graph still rejects requirement-bearing purchases.
This does not enable Creation's separately versioned selectable-quality grammar.

Supported selected-source variants keep the stock identity/forbidden shape and
have a literal nonnegative, ungrouped threshold offset and a positive integer limit (or the
existing native `False` unlimited flag). New effects, expressions, precedence on
the quality bonus itself, first-level effects, extra requirements, suppression,
or missing sources remain unavailable. A typed reason identifies the exact
limitation. No new quality instances are saved and no acquisition is performed.

For the natural CHA 3 / Con 2 / Negotiation 4 fixture, the stock accepted rating
is 3 and the offset is 3 boxes on each track. Each track rounds separately:

| Physical / Stun | Before or expired Con / Negotiation | Active Con / Negotiation |
| --- | ---: | ---: |
| 2 / 2 | 5 / 7 | 3 / 5 |
| 3 / 0 or 0 / 3 | 4 / 6 | 3 / 5 |
| 5 / 5 | 3 / 5 | 3 / 5 |
| 6 / 0 | 3 / 5 | 2 / 4 |
| 6 / 6 | 1 / 3 | 1 / 3 |
| 9 / 9 or 10 / 10 | 0 / 1 | 0 / 1 |

An existing personal level plus the stock requested three exceeds stock limit
three. There is no proved partial-grant rule, so that active case is unavailable.
A retained **test variant** with literal limit four admits all three requested
levels alongside the existing one: at P7/S7, Con is 1 and Negotiation 3; after
expiry only the personal offset remains. This is a selected-source variant test,
not a claim that stock SR5 allows four levels. The sustaining kernel test checks
P6/S0 with one ordinary -2 sustaining penalty: Con 0, Fast Talk specialization 2,
Negotiation 2, while an unrelated five-die skill and defense remain 1.

### Remaining scope

No general drug stacking, re-dose, new recipe/grade/profile, automatic duration,
crash, addiction outcome, or obligation resolution is added. A complete High Pain
Tolerance grant must fit the selected quality limit and its stock forbidden
Damage Compensators/Pain Resistance requirements. A failed requirement or unknown
quality bonus withholds this dose's two social pools and Social limit, including
uninjured reads: native drug generation aborts on a failed requirement rather
than admitting partial quality or attribute improvements. This does not undo an
already recorded consumption or resolve its pending aftermath. Other skills, drain/fading, resistance,
condition capacities, base sheet attributes, Physical/Mental limits and printed
sheet totals are unchanged. In particular,
`CharacterSheetOwnerGraph.CapturePlayCasting5296` still uses
`TryEvaluateCurrentDrain` for native characters; that path reads natural attributes
and has no temporary dose input. It must not be relabeled as effective drain.
Native Composure/Memory include wounds while Core's current `Other` and sustaining
replay omit them; this patch does not silently broaden that inconsistent path.
