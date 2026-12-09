# Frozen completion replay inputs

These archives contain the **original** synthetic captures, losslessly packaged
for a clean Chummer6 checkout. They are test data, not newly generated expected
results. The replay tests read them directly from `TestFiles/CompletionHistory`
beside the test assembly. Both test projects copy them there during a build.
No account, network access, host workspace, environment variables, or capture
step is required for the three replay/identity methods.

| Archive | Original capture | Manifest SHA-256 |
| --- | --- | --- |
| `graph352.zip` | integration354, pre-graph assessment V2, 2026-10-19 | `1775a17fa9bebe1d84b0e0a6076659f5ce73fa8fbfd298ee597a1e5c76b9cae3` |
| `history540.zip` | integration556, pre-purchase rule-source V1, 2026-10-20 | `349c59dae9f1800c69c04ae5fe15b063a0a90091468405e490d97ec955748de8` |

`sha256.json` and every payload inside each ZIP are unchanged, including JSON
formatting, timestamps, identifiers, old serialized schemas and embedded digests.
The ZIP is only a transport wrapper. Do not normalize, redact, rewrite, or reseal
the captured bytes to make a later implementation pass.

The history540 implementation-manifest SHA-256 is
`cd5b28eeb45d77345e10ff053cf4dd3bca96280cc507b517a7caa5f88449af27`.
Its 1,428 source/build-input identities and the capture process identity remain
inside the original packet. Those hashes describe the historical source; they
do not establish that the current checkout is that source. `provenance.json`
records the producer and historical source-manifest identities. The graph
producer is retained as `GraphHistoryCapture.cs.txt` for inspection, not compiled
as a current-source test.

Both captures used `ReadyContext`'s synthetic **Finalization Runner / Finalizer**,
not an imported player document. Graph352 adds a synthetic apartment and the
test-only Core332 setting. History540 has no custom overlays or selected packs;
its 14 retained XML files were checked against this Chummer6 repository's data.
Thirteen match byte-for-byte; `settings-all-sources.xml` has the same XML content
with the historical `XDocument.Save` formatting/BOM. The archive retains that
original formatting. The stored `/work/...` paths, GUIDs and process identity are
synthetic capture metadata; no credentials, player/account data, signing material,
private rule packs, or external provider inputs are included.

Offline byte verification, from the repository root:

```sh
python3 Chummer.Tests/TestFiles/CompletionHistory/verify.py
```

After the normal local test build, the focused methods are:

```sh
dotnet test Chummer.Tests/Chummer.Tests.csproj --no-build -c Release -f net10.0 \
  --filter 'FullyQualifiedName~SourceHistory540_Current_Core_refuses_historical_capture_before_writes|FullyQualifiedName~Complete352_History_phase2_replay_exact_pre_graph_V2_bytes|FullyQualifiedName~SourceHistory540_Replay_exact_pre_purchase_V1|FullyQualifiedName~SourceHistory540_Reject_mismatched_baseline_and_source_identity'
```

Directory overrides `CHUMMER_GRAPH352_REPLAY_PATH` and
`CHUMMER_V1_HISTORY540_REPLAY` remain supported for independently retained copies.
An invalid override fails; it never falls back to the packaged copy. Supplied
history540 `BASELINE_DIGEST`/`SOURCE_DIGEST` variables must match the frozen pins.
Missing files, changed bytes, and identity mismatches fail the replay tests.

The default current-Core build executes
`SourceHistory540_Current_Core_refuses_historical_capture_before_writes`.
It invokes the same capture entry point, expects an explicit current-V2 refusal,
checks that its fresh destination remains absent, and authenticates all original
payloads, the implementation manifest and the original producer source identity.
It also checks the retained bytes again after refusal. This is a modern negative
regression, **not** a historical capture or proof that semantic replay passes.
The two modern history540 replay/identity methods remain separate and unchanged.

`SourceHistory540_Capture_pre_purchase_V1` is available only in an explicit
`SOURCE_HISTORY540_OLD_WRITER` build, following the Upgrade1025 old-writer pattern.
Use an isolated build copy of the real pre-purchase integration556 source and its
historical dependencies, with this test file as an overlay. Keep an unmodified
original source tree for `CHUMMER_V1_HISTORY540_SOURCE_ROOT`; do not point that
variable at the overlaid build copy. The producer requires all 1,428 original
source/build-input hashes, the frozen implementation-manifest SHA-256
`cd5b28eeb45d77345e10ff053cf4dd3bca96280cc507b517a7caa5f88449af27`,
a fully qualified unused capture destination, and absence of
`RuleSourceExecutionV2`. It refuses V2 before any capture writes even when the
old-writer define is enabled. Missing producer variables remain inconclusive;
identity mismatches remain failures. Never label either outcome a capture pass.

With those historical prerequisites prepared, the opt-in command is:

```sh
CHUMMER_V1_HISTORY540_CAPTURE="$unused_private_destination" \
CHUMMER_V1_HISTORY540_SOURCE_ROOT="$unmodified_original_source" \
CHUMMER_V1_HISTORY540_SOURCE_MANIFEST="$original_implementation_json" \
CHUMMER_V1_HISTORY540_SOURCE_DIGEST=cd5b28eeb45d77345e10ff053cf4dd3bca96280cc507b517a7caa5f88449af27 \
dotnet test "$isolated_old_writer_build/Chummer.Tests/Chummer.CreationResources.Tests.csproj" \
  -c Release -f net10.0 -p:DefineConstants=SOURCE_HISTORY540_OLD_WRITER \
  --filter 'FullyQualifiedName~SourceHistory540_Capture_pre_purchase_V1'
```

This command is a historical producer recipe, not an instruction to regenerate
or replace `history540.zip`. The actual original integration556 capture passed
on 2026-10-20; its pinned TRX digest and source identities are in `provenance.json`.
That earlier success is distinct from any tests of newer beta/current source.
A current build tests refusal and, independently, reader compatibility with those
frozen bytes. It cannot provide a new successful execution of the old producer.

Provisioning does not imply semantic compatibility. At packaging time, both the
unchanged cached tests and the patched replay bodies failed original-document
JSON roundtrip checks with cached Core dependencies. Those failures remain
visible; no expected bytes or comparison assertions were relaxed. A current
candidate build and successful semantic replay are still required for acceptance.
