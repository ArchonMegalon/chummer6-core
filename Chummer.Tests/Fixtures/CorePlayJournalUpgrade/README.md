# Core Play journal wording upgrade regression

`run.py` is an offline, focused .NET 10 console harness. It builds source overlays,
not the solution or the production projects. It does not publish or use a runner.

The old writers are pinned to `61694002` and `3c52d74`. Their durable service,
reducer and session helpers, authority resolver, JSON/digest encoder, file journal,
and replica store are extracted from retained Git objects and compiled without
editing those sources. Each build writes `provenance.json` with the full commit,
Git blob IDs, source SHA-256 values, and every shared assembly's SHA-256.
It also records the harness hash and the shared catalog's XML hashes.

**These are not full historical release binaries.** The controller's supplied
managed references provide the contracts, canonical character derivation,
finalization test support, and other dependencies. Those references are not
claimed to be `61694002` or `3c52d74`. Both writers and the candidate use the same
reference snapshot. The test isolates the audited journal/authority wording
change; it is not a general old-release compatibility certification.
The shared catalog is the retained checkout's catalog, not a reconstruction of
each release's entire catalog.

The synthetic note authority obtains the consumption diagnostic verbatim from
its writer's retained resolver source. Its digest is calculated by that writer's
retained production encoder. The Edge case uses the controller's existing
`ReadyContext` to bootstrap and actually finalize an SR5 character, then the old
resolver projects the persisted character and the old journal service spends
one Edge. No hand-entered old digest, candidate-generated expected digest,
confidential character, or audit attachment is used.

`retained-fixtures.zip` retains both old writers' note and Edge journals, expected
receipts, finalized synthetic workspace, source/reference provenance, and passing
generation/same-version results. Its SHA-256 is in `retained-fixtures.sha256`.
It was generated using 42 unmodified production source files per writer and 29
shared managed references. The default run verifies and extracts this archive;
`--regenerate-fixtures` instead creates the journals again from the old sources.

## Run

From the repository root, using the retained objects and compiled references in
this packet:

```sh
retained=/path/to/core-checkout-with-both-revisions
references=/path/to/compatible-managed-assemblies
python3 Chummer.Tests/Fixtures/CorePlayJournalUpgrade/run.py \
  --source-repo "$retained" \
  --references "$references" \
  --candidate 3c52d74 \
  --work ../tmp/journal-wording-baseline
```

This baseline should fail the `61694002` to `3c52d74` upgrade checks with
`canonical-base-or-runtime-changed`. Same-version controls and fresh-journal
controls must pass. A failure is an ordinary nonzero process exit, not an
expected-failure assertion that could conceal a regression.

The recorded `WORKTREE` baseline at unchanged `3c52d74` ran 16 archive-based
cases: 12 passed and exactly four failed (the old note/Edge successor probes in
two processes). `baseline-results.json` records those results. Both old writers'
same-version controls, `3c52d74` readback, recovery/idempotency and rejection
checks, and fresh-journal controls passed. With the repair, all 16 cases passed, including repeated fresh-process reads of both retained generations. Hosted checks, native Windows execution and a full-suite run are separate.

To test a candidate repair, use the same references and retained objects:

```sh
python3 Chummer.Tests/Fixtures/CorePlayJournalUpgrade/run.py \
  --source-repo "$retained" \
  --references "$references" \
  --candidate-repo /absolute/path/to/repair/checkout \
  --candidate WORKTREE \
  --work ../tmp/journal-wording-repair
```

`WORKTREE` reads the repair's relevant tracked and newly added session source
files. For files absent from a sparse checkout, it reads that HEAD's exact blob
from `--source-repo`; unavailable objects fail rather than fetching.
Alternatively pass a committed revision to `--candidate`. The repair run must
pass every case. Regeneration may take longer because it finalizes the real SR5
fixture. Catalog access is read-only through a scratch-directory symlink to the
retained repository's `Chummer` directory. Generated state stays in `--work`.

## Checks and artifacts

The retained journals were created by each old writer in its own process;
regeneration repeats that step. Same-version controls run before successor checks. Each journal
is then opened by the successor in two separate processes, each of which creates
two fresh store/service instances and checks:

- The original note or remaining Edge, one original event, and one operation.
- Recovery returns the exact stored original receipt.
- Retrying the identical acknowledged request does not append or spend again.
- Changed owner, runner, edition, runtime, source digest, and mechanical authority
  are rejected even when the changed authority has a valid recomputed digest.
- Journal file paths, content hashes, lengths, and write timestamps do not change.

The same candidate creates and reopens fresh note and Edge journals as controls.
`results.json` and individual case logs identify every executed pass/failure.
The fixture directories retain `expected.json`, the old `authority.json`, actual
journal bytes, and the finalized workspace for inspection. Expected files are
written only by the old writer process (or by the candidate for its explicitly
named fresh controls). Subsequent runs reuse complete fixture directories.
Incomplete generated journals can be discarded on retry; finalized input is
retained to avoid repeating costly setup. `fixture-manifest.json` checks the
retained file set and bytes on rerun; `writer-provenance.json` preserves the
writer build's source/reference provenance.

The probe source is guarded by `CORE_PLAY_JOURNAL_UPGRADE`, so it does not add a
second entry point to the normal test project. This focused harness does not run
hosted checks, native Windows tests, or the full test suite.
If the repair changes dependencies outside the compiled session/file-store
source slice, the controller must supply corresponding updated references.
