# Public Core runtime package handoff

## Product source and package recipe are separate commits

The product-source commit may change runtime code, project inputs and source
tests. It cannot satisfy a previous release's recipe-only delta. PR 185 keeps
the historical `1535d80aae4e64a4d01f4d2e0765295a6293aac5` recipe frozen while
integrating the Android playtime source. `runtime-source-preseal.py --stage`
positively identifies that source stage using the exact historical tool, lock
and package-verifier bytes. A partial recipe update fails; a failed successor
recipe never falls back to source-stage success.

In this stage, `source-regressions` restores the actual checked-out product from
the digest-locked owner feed and isolated, source-mapped package cache. It runs
the existing authority, workspace and calendar regressions plus every changed
`Chummer.Tests` fixture relative to verified main
`4833329698172449d6f51d89a61198502ee4dc43`. The affected-test TRX must show each
selected fixture executed and passed. Owner-package and sibling-DLL guards
remain required. The required `no-siblings` job checks source success and the
source boundary, and explicitly reports that runtime packages are unqualified.
It does not pack, export or upload a runtime bundle, and publication is disabled.

SDK extraction in source CI uses only the SHA-256-pinned extraction tool read
from that immutable main commit. It calls that tool's existing digest-bound,
bounded archive extractor with its fixed SDK SHA-512. This separates SDK archive
integrity from release-recipe qualification. It does not substitute main's
product files for the changed source or relax the runtime package CLI.

After the product-source commit is accepted, a separate recipe commit pins its
exact SHA, advances the candidate version, and updates the existing four allowed
recipe files. Build-authority/project hashes and package inventories must come
from the real recipe inputs and built, validated bytes. The full runtime
repository validator and complete authority test suite then run before the
unchanged isolated package consumer, receipt and export checks. Only this
successful `recipe` stage can upload a runtime bundle or enter the main-push
publisher. Source-stage success is never package or publication evidence.

The Core package-plane workflow publishes a secret-free GitHub Release only
after the exact `main` push passes the existing no-siblings package authority.
This makes the runtime bundle readable by the public Hub workflow without a
cross-repository token.

## Contract

For Core commit `<sha>`, the producer uses only these commit-derived names:

- release tag: `core-runtime-package-plane-<sha>`
- bundle: `chummer-core-runtime-package-plane-<sha>.zip`
- receipt: `chummer-core-runtime-package-plane-<sha>.public-handoff.json`

The publisher downloads the Actions artifact by the numeric ID emitted by the
current build job. Using `actions: read`, it obtains the authenticated artifact
and run-attempt metadata and the raw outer archive. It requires the API
repository, run ID, attempt, workflow identity, head SHA, and head tree to match
the exact `main` push, then hashes the raw archive before parsing any member.

The public bundle is a deterministic, stored-only ZIP of the exact eight
packages, runtime inventory, runtime lock, and no-siblings v3 receipt produced
by that successful workflow. The v2 public receipt binds every member SHA-256
and size, the public bundle SHA-256 and size, and the raw Actions artifact ID,
SHA-256, size, authenticated metadata projection, run attempt, workflow
identity, head SHA, and head tree. It contains no credentials.

Publication runs in a separate job. The build job keeps `contents: read`; only
the main-push publication job receives `contents: write`. Checkout credentials
are not persisted. Before publication, the job requires the release to be
absent, then atomically creates the lightweight Git tag directly at the exact
commit. Any pre-existing or concurrently created tag conflicts instead of being
reused. Release creation uses `--verify-tag` and never uses an overwrite
command. A partial or repeated publication therefore fails closed and requires
explicit forensic cleanup.

After creating the release, the workflow downloads the release API response
and Git tag response plus both assets without an authorization header. It
requires the release to name the exact tag and the lightweight Git tag to name
the exact commit, non-draft/non-prerelease posture, exactly two uploaded assets,
GitHub's SHA-256 metadata, and byte-for-byte agreement with the local receipt.
The release `target_commitish` field is intentionally not authority because
GitHub ignores it when the Git tag already exists.

## Consumer authority

The GitHub Release is transport, not a trust root. A Hub change must review and
pin all of the following before consuming a new Core handoff:

1. the full Core commit and commit-derived release tag;
2. the exact workflow run, attempt, workflow identity, head tree, and Actions
   artifact ID represented in the receipt;
3. the receipt asset name, SHA-256, and size;
4. the bundle asset name, SHA-256, and size from that receipt;
5. the receipt's exact 11-member inventory and package provenance.

The Hub consumer must download anonymously, reject redirects outside HTTPS,
enforce tight byte/member bounds, compare the pinned receipt before extraction,
and validate only an immutable byte snapshot. Moving a tag, editing a release,
or replacing an asset then fails the Hub's independent digest authority.

Repository administrators can still delete releases or force-move tags. That
can cause denial of service, but it cannot substitute package bytes accepted by
a correctly pinned Hub authority. The producer intentionally does not publish
on pull requests, forks, dispatches, or non-main branches.
