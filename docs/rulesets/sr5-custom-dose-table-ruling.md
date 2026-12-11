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
saved clock, never wall time. Contributions are review data; the existing shared
conditional-effect owner has not been integrated into sheet totals or Play dice
pools. High Pain Tolerance is retained as a rated contribution, not dropped.
Crash and addiction obligations remain visible after expiry in the typed review
and HTML sheet. No subsequent dose is allowed while they are outstanding. This
patch does not implement a way to discharge them or automated stacking.

The existing Android 466 inspector supplies no ruling or campaign time. It needs
explicit inputs, confirmation, the returned apply request and saved-clock
controls before a native consume-to-empty journey can use this Core capability.
No Android source, SDK, package recipe or release configuration is changed here.

## Regressions and verification scope

`FileWorkspaceStoreAppliedAmend9976Tests.DrugDose.cs` uses real recipe acquisition,
retained catalog admission and normal FileWorkspaceStore services. It covers
one initial unit, one saved use/zero stock, unchanged preview, stable inspection
retry, receipt replay, stale revision, changed ruling/digest, explicit clock
progression and reopened outstanding aftermath. A real Charmer recipe proves
confirmation cannot enable an unsupported recipe. It uses the repository's
existing pinned applied-amend fixture.

These service regressions require the repository test runner. This worker did
not run them, a product build, native/device acceptance or hosted checks. The
handoff verification receipt separately records only checks actually executed.
