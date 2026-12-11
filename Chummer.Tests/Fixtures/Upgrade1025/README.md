# Upgrade1025: immutable pre1008 writer export

This packet is a synthetic test character saved by the actual pre1008 Core
writer on 2026-10-21. It is not a current-reader recreation of an old record.
The original `Upgrade1025_export_pre1008_fixture` MSTest passed before the
packet was sealed. The export reopened its copied workspace under that same
old reader and replayed the original receipt before writing the manifest.

The character is the test helper's `Finalization Runner` / `Finalizer`, with
`Old confirmed home` in the artificial Harbor 1025 / North 1025 / Quay 1025
location. No player character, account, credential, or host path is included.
All 53 retained files (7,188,618 bytes) are copied unchanged. Do not edit,
normalize line endings, migrate, or reseal them. The scoped `.gitattributes`
keeps exact bytes on checkout, including Windows checkouts, and exempts only
the sealed inputs from whitespace cleanup. Their manifest checks remain mandatory.

## Identity and provenance

The manifest SHA-256 is
`ce69b41e230f13de50d465d8842a543463de27386af3abbcfad0aaf1a540cb1f`.
The test pins that value in source, checks `manifest.sha256`, the complete file
inventory, every file hash, and these original writer identities:

| Original input | SHA-256 |
| --- | --- |
| Source-data compiler source | `700d9735d2fae996e38c5b2685a103f6937552a75ec30eba84b6a0676f790f21` |
| Infrastructure assembly | `b80a9011db295eb8f107cb15faa76ebf9da673422fe29a14cd06208a0d3abdd9` |
| Application assembly | `728cc69d08afb4a28f9e975d134fd8702183dbb2b6bd4116f855ae5790a69f23` |
| Contracts assembly | `be3ff38659ce48cf7a0c8d58dc697c6a97b97ca3469e855787f997f9a874a9b9` |
| Original exporter test source | `001c08fbbc02f4fb26997c17aeabbbed7478b911a2e0f9fd168925713617d8c2` |
| Original exporter test assembly | `29595dae381a5482ac203559c1a00992212ebced41ee0a3caec43cfbc47514ad` |

The retained compiler source and all three production assemblies were hashed
again when admitting this packet. All match the original exporter assertions.
The original passing TRX and export validation were checked; they are not
new-reader test results and are not needed to run tests from a checkout.

The 43 source XML files were audited against Core commit
`dfd69aa98b317b3ba7f6385b0fc3f114d713df12`: 41 are byte-identical to
`Chummer/data`; `settings-all-sources.xml` differs only in serialization, and
`lifestyles.xml` adds the artificial city above plus serialization changes.
Their existing license notices are preserved under the repository LICENSE.
The remaining files are synthetic saved state, the original request and
receipt, writer projections, store slot/lock files, and the sealed manifest.
A scan of all packet bytes found no host paths, email addresses, private-key
headers, bearer tokens, or credential assignment markers.

## Running the reader tests

From an ordinary source checkout, no private packet or environment variable
is required:

```sh
dotnet test Chummer.Tests/Chummer.Tests.csproj -f net10.0 -c Release \
  --filter 'FullyQualifiedName~Upgrade1025_'
```

The loader locates this directory from the build output's checkout ancestry,
with the compiled test source location as a fallback for relocated shard
runners. If distributing a detached test binary without its source checkout,
copy this whole directory and set `CHUMMER_UPGRADE1025_PACKET` to that copy
(the directory containing `fixtures/pre1008`). An explicit override must
contain the exact pinned packet; missing or changed data fails closed.
Each test copies the workspace into a unique OS temporary directory, removes
that copy on disposal, and leaves the packet unchanged.

The old-writer export entrypoint remains behind
`LIFESTYLE_UPGRADE1025_OLD_WRITER`; it requires explicit
`CHUMMER_UPGRADE1025_PACKET` and `CHUMMER_UPGRADE1025_OLD_COMPILER` paths, asserts
the old writer hashes, and refuses an existing fixture destination. Normal
reader tests never run it and never regenerate old facts with a new reader.

## Current-reader limitation discovered during intake

The focused run against the retained 2026-12-09 reader executes all 21 cases:
3 pass and 18 fail. The old draft shape, receipt ledger and bootstrap binding
validate. `CharacterCreationContactsDraftRules.HasCurrentQualityAuthority`
rejects the historical quality authority, so contacts loading and lifestyle
authority review return `creation-lifestyles-authority-unavailable`.
The review-dependent assertions remain unchanged. Supplying this packet fixes
the missing-input blocker; it does not claim that public CI is green. The
current-reader compatibility failure must be fixed without rewriting this
packet or weakening the review, completion, replay, and negative cases.
