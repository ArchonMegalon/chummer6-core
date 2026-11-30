# Imported Career sustained spell regression

This focused console check uses `FileWorkspaceStore`, the public frozen-source
restore service, and `WorkspaceCharacterSustainedSpellService`. It needs an
explicitly supplied synthetic SR5 Career source closure (`runner.archive`) and
its `WorkspacePrivateRuleSourceClosureBinding` JSON. The fixture must use the
local test owner, have a saved revision, legacy null auxiliary state, no sustained casts, and already know
the requested supported sustained spell. Its frozen sources must admit the
character; the receiver deliberately has no ambient source catalog.

Keep source-bearing fixture bytes and the generated evidence outside the public
repository. Do not use a personal character as a public regression artifact.

After building this project with the repository's governed dependencies, run
each phase in a separate process, keeping the state and proof paths identical:

```text
dotnet ImportedCareerSustainedSpell.FocusedTests.dll import STATE PROOF runner.archive binding.json Armor
dotnet ImportedCareerSustainedSpell.FocusedTests.dll exercise STATE PROOF runner.archive binding.json Armor
dotnet ImportedCareerSustainedSpell.FocusedTests.dll reopen STATE PROOF runner.archive binding.json Armor
```

Use a new STATE and PROOF for each run. `import` refuses a nonempty target.
`exercise` checks Force 3 / two net hits, the Core minus-two modifier, read-only
preview, explicit cancellation, rejected owner/revision changes, exact receipt
and saved payload, retained rule provenance and unchanged unrelated character
data. `reopen` checks those saved bytes and the receipt in a fresh process.
The optional `baseline` phase asserts the pre-fix unavailable catalog and makes
no character changes; it is intended only for demonstrating the regression
against the old assemblies.

These are managed Core checks. They do not assert native Windows or Android UI
acceptance, signing, packaging, publication, or physical-device behavior.
