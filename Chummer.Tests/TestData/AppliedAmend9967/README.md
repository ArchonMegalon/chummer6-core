These are the original synthetic XML inputs for the applied-amend regressions.
They contain one fictitious gear item and three selected source directories.
The ordered override/custom/amend operations produce costs of 10 (baseline),
80 (First then Second), and 50 (Second then First). The tests retain the full
source capture, remove the disposable source directory, and replay it cold.

The 15 XML files (43,405 bytes) match the retained 9967 fixture manifest exactly.
The original synthetic character export is deliberately absent: these tests
create their own character through the existing fixtures and creation services.
The selected settings file is the original Chummer6 `settings-all-sources.xml`
with only the Priority profile's empty custom-directory selection replaced by
Seed9967, First, Second. The synthetic manifests use fixed GUIDs.

The 9976 stored-workspace tests also require complete `Chummer/data` and
`Chummer/lang` XML trees. All 56 original frozen XML files (16,908,410 bytes)
are already tracked, byte for byte, in Chummer6 Core at commit
`dfd69aa98b317b3ba7f6385b0fc3f114d713df12`. No installed application, download,
private archive, predecessor checkout, or newly generated catalog is needed.

`AppliedAmendFixtureData` finds the source checkout from the test binary or
working directory. With a normal source checkout, neither environment variable
is needed:

```sh
dotnet test Chummer.Tests/Chummer.Tests.csproj -f net10.0 --no-restore \
  --filter 'FullyQualifiedName~AppliedAmendFixtureDataTests|FullyQualifiedName~AppliedAmend9967_|FullyQualifiedName~FileWorkspaceStoreAppliedAmend9976Tests.AppliedAmend9976_'
```

The existing restore/build prerequisites still apply. The ordinary Windows
acceptance methods remain Windows-only and require the existing unelevated
native runner. This fixture repair does not turn them into Linux passes.

For relocated test binaries, the existing explicit overrides remain supported:

- `CHUMMER_AMEND9967_FIXTURE`: this directory, or the original fixture directory.
- `CHUMMER_AMEND9976_BASE_SOURCES`: the pinned Chummer6 `Chummer` directory
  containing both complete XML trees.

An explicitly supplied invalid path fails; it never falls back to another
catalog. Both sources are verified before the tests copy them into disposable
directories. Missing, extra, or changed XML fails with an input error. Preserve
the original LF bytes in the base checkout (`core.autocrlf=false`); a checkout
that transforms their bytes is not the frozen input.

Digest framing is UTF-8 of each ordinal-sorted relative path, NUL, lowercase
SHA-256 of that file's actual bytes, and LF, then SHA-256 of the entire framing.
Paths use `/`. Only XML under the named trees is included; the unused native
character export is outside those trees.

| Input | Trees | Files | SHA-256 |
| --- | --- | ---: | --- |
| Synthetic fixture | `baseline/customdata`, `amended/customdata`, `initialize/data` | 15 | `e3542d18d94341f94c9ad9bd880e648308b8d1a15267c359255d3bde0863e304` |
| Complete base | `data`, `lang` | 56 | `1fc34f3c67c86301365564584a9481db166c5f87acbc08f1b96bb6a0ef41a09b` |

Keep these pins independent of generated manifests. If the production catalogs
change, restore the pinned test input explicitly rather than weakening the
original regression or silently refreshing its expected hashes.
