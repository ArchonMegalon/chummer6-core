#!/usr/bin/env bash
set -euo pipefail

script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd -P)"
source "$script_dir/_env.sh"

# Restore graphs differ from the checked-in developer locks. Keep generated
# locks per project under obj, including restores in the bootstrap child shell,
# so both source and consumer retain their exact tracked source authority.
export NuGetLockFilePath=obj/package-plane.packages.lock.json
export RestorePackagesWithLockFile=true

lock_path="$repo_root/eng/package-plane.lock.json"
runtime_lock_path="$repo_root/eng/runtime-package-plane.lock.json"
bootstrap_script="$repo_root/scripts/ai/bootstrap-owner-contracts-feed.py"
runtime_plane_script="$repo_root/scripts/ai/runtime-package-plane.py"
# Existing callers retain the declared owner bootstrap and nuget.org source.
# Local offline execution must be selected explicitly; it never bootstraps.
source_mode="${CHUMMER_PACKAGE_PLANE_SOURCE_MODE-declared-source}"
case "$source_mode" in
  declared-source)
    if [[ -v CHUMMER_PACKAGE_PLANE_OWNER_FEED || -v CHUMMER_PACKAGE_PLANE_OFFLINE_SOURCE ]]; then
      echo "offline inputs require explicit offline source mode" >&2
      exit 1
    fi
    feed_root="$repo_root/.tmp/ai/local-nuget"
    offline_source=""
    ;;
  offline)
    feed_root="${CHUMMER_PACKAGE_PLANE_OWNER_FEED:?set a validated offline owner feed}"
    offline_source="${CHUMMER_PACKAGE_PLANE_OFFLINE_SOURCE:?set the offline package archive source}"
    for package_plane_input in "$feed_root" "$offline_source"; do
      if [[ "$package_plane_input" != /* || ! -d "$package_plane_input" ]]; then
        echo "package-plane inputs must be absolute local directories: $package_plane_input" >&2
        exit 1
      fi
    done
    ;;
  *) echo "unsupported package-plane source mode: $source_mode" >&2; exit 1 ;;
esac
package_plane_dotnet="${CHUMMER_PACKAGE_PLANE_DOTNET:-dotnet}"

offline_properties=(
  '-p:TargetFramework=net10.0'
  '-p:TargetFrameworks=net10.0'
  '-p:RuntimeIdentifier='
  '-p:RuntimeIdentifiers=linux-x64'
  '-p:ChummerDesktopRuntimeIdentifiers=linux-x64'
  '-p:SelfContained=false'
  '-p:NuGetAudit=false'
  '-p:RestoreAdditionalProjectSources='
  '-p:RestoreFallbackFolders='
  '-p:DisableImplicitNuGetFallbackFolder=true'
  '-p:UseChummerEngineContractsLocalFeed=false'
  '-p:ChummerUseLocalCompatibilityTree=false'
  '-p:ChummerUseLockedOwnerContractPackages=true'
  '-p:UseSharedCompilation=false'
  '-p:BuildInParallel=false'
  '-p:RestoreBuildInParallel=false'
)
dotnet() {
  if [[ "$source_mode" != offline ]]; then
    command "$package_plane_dotnet" "$@"
    return
  fi
  case "${1:-}" in
    restore|build|pack|test)
      command "$package_plane_dotnet" "$@" "${offline_properties[@]}" \
        "-p:RestoreConfigFile=$nuget_config" ;;
    *) command "$package_plane_dotnet" "$@" ;;
  esac
}
if [[ "$(dotnet --version)" != 10.0.103 ]]; then
  echo "package-plane requires exact SDK 10.0.103" >&2
  exit 1
fi

write_package_nuget_config() {
  python3 - "$1" "$2" "$offline_source" "$source_mode" <<'PY'
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

destination, owner_feed, package_source, source_mode = sys.argv[1:]
if source_mode == "declared-source":
    package_source = "https://api.nuget.org/v3/index.json"
    source_key = "nuget.org"
elif source_mode == "offline":
    source_key = "offline-packages"
else:
    raise SystemExit("unsupported package-plane source mode")
configuration = ET.Element("configuration")
sources = ET.SubElement(configuration, "packageSources")
ET.SubElement(sources, "clear")
ET.SubElement(sources, "add", key="locked-owner-contracts", value=owner_feed)
other_source = ET.SubElement(sources, "add", key=source_key, value=package_source)
if source_mode == "declared-source":
    other_source.set("protocolVersion", "3")
mapping = ET.SubElement(configuration, "packageSourceMapping")
for key, pattern in (("locked-owner-contracts", "Chummer.*"), (source_key, "*")):
    source = ET.SubElement(mapping, "packageSource", key=key)
    ET.SubElement(source, "package", pattern=pattern)
ET.ElementTree(configuration).write(Path(destination), encoding="utf-8", xml_declaration=True)
PY
}
inventory_name="chummer-owner-contracts.inventory.json"
candidate_inventory_name="chummer-core-candidate-engine-contract.inventory.json"
candidate_runtime_inventory_name="chummer-core-candidate-gm-edit-runtime.inventory.json"
runtime_inventory_name="chummer-core-runtime-packages.inventory.json"
candidate_version="0.0.0-packageplane.candidate.v20261208.195323.sh01fec7f0e4c42"
runtime_source_commit="01fec7f0e4c427ea2d0b70f032ab6c05b2f5ba3c"
candidate_id="Chummer.Engine.Contracts"
candidate_runtime_id="Chummer.Engine.GmCharacterEdits"
candidate_repository="https://github.com/ArchonMegalon/chummer6-core.git"
receipt_path="${CHUMMER_PACKAGE_PLANE_RECEIPT:-$repo_root/.artifacts/package-plane/no-siblings.generated.json}"
locked_version="$(python3 "$bootstrap_script" --repo-root "$repo_root" --print-version)"

python3 "$runtime_plane_script" --repo-root "$repo_root" --lock "$runtime_lock_path"

if [[ "$source_mode" == declared-source ]]; then
  bash "$script_dir/bootstrap-contracts-feed.sh"
fi
python3 "$bootstrap_script" \
  --repo-root "$repo_root" \
  --feed "$feed_root" \
  --validate-only

temporary_root="$(mktemp -d "${TMPDIR:-/tmp}/chummer-core-package-plane.XXXXXX")"
cleanup() {
  case "$temporary_root" in
    "${TMPDIR:-/tmp}"/chummer-core-package-plane.*) rm -rf "$temporary_root" ;;
    *) echo "refusing to remove unexpected package-plane path: $temporary_root" >&2 ;;
  esac
}
trap cleanup EXIT
normal_packages="$temporary_root/normal-packages"
mkdir -p "$normal_packages"
if [[ "$source_mode" == offline ]]; then
  nuget_config="$temporary_root/normal.NuGet.Config"
  write_package_nuget_config "$nuget_config" "$feed_root"
fi

# Prove the normal developer graph is coherent: the local Engine project at
# 0.0.0-local must win while Registry/Play/Run resolve as the locked packages.
dotnet restore "$repo_root/Chummer.Application/Chummer.Application.csproj" \
  --force \
  --no-cache \
  --nologo \
  -m:1 \
  -p:RestorePackagesPath="$normal_packages" \
  -p:RuntimeIdentifiers=linux-x64 \
  -p:UseSharedCompilation=false

python3 - "$repo_root/Chummer.Application/obj/project.assets.json" "$locked_version" <<'PY'
import json
import sys
from pathlib import Path

assets_path = Path(sys.argv[1])
locked_version = sys.argv[2]
payload = json.loads(assets_path.read_text(encoding="utf-8"))
libraries = payload.get("libraries") or {}
expected = {
    "Chummer.Engine.Contracts/0.0.0-local": "project",
    f"Chummer.Hub.Registry.Contracts/{locked_version}": "package",
    f"Chummer.Play.Contracts/{locked_version}": "package",
    f"Chummer.Run.Contracts/{locked_version}": "package",
}
for identity, expected_type in expected.items():
    observed = libraries.get(identity)
    if not isinstance(observed, dict) or observed.get("type") != expected_type:
        raise SystemExit(
            f"normal dependency graph mismatch for {identity}: {observed!r}"
        )
owner_identities = {
    identity for identity in libraries
    if identity.split("/", 1)[0] in {row.split("/", 1)[0] for row in expected}
}
if owner_identities != set(expected):
    raise SystemExit(f"unexpected normal owner-contract identities: {sorted(owner_identities)}")
for log in payload.get("logs") or []:
    if log.get("code") == "NU1605" or str(log.get("level", "")).lower() == "error":
        raise SystemExit(f"normal dependency graph restore error: {log}")
print("normal-owner-contract-graph: ok (local Engine + locked owner packages)")
PY

consumer_parent="$temporary_root/consumer"
consumer_root="$consumer_parent/chummer6-core"
isolated_feed="$temporary_root/feed"
isolated_packages="$temporary_root/packages"
isolated_cli_home="$temporary_root/dotnet-cli"
nuget_config="$temporary_root/NuGet.Config"
mkdir -p "$consumer_parent" "$isolated_feed" "$isolated_packages" "$isolated_cli_home"

python3 - "$feed_root/$inventory_name" "$feed_root" "$isolated_feed" <<'PY'
import json
import shutil
import sys
from pathlib import Path

inventory_path, source_root, target_root = map(Path, sys.argv[1:4])
payload = json.loads(inventory_path.read_text(encoding="utf-8"))
for row in payload["packages"]:
    expected = row["file_name"].lower()
    matches = [path for path in source_root.glob("*.nupkg") if path.name.lower() == expected]
    if len(matches) != 1:
        raise SystemExit(f"expected exactly one inventoried package for {row['id']}")
    shutil.copy2(matches[0], target_root / matches[0].name)
shutil.copy2(inventory_path, target_root / inventory_path.name)
PY

python3 "$bootstrap_script" \
  --repo-root "$repo_root" \
  --feed "$isolated_feed" \
  --validate-only

git clone --quiet --no-hardlinks "$repo_root" "$consumer_root"
git -C "$consumer_root" checkout --quiet --detach "$(git -C "$repo_root" rev-parse HEAD)"

test ! -e "$consumer_parent/chummer-hub-registry"
test ! -e "$consumer_parent/chummer.run-services"
test ! -e "$consumer_parent/chummer-core-engine"

write_package_nuget_config "$nuget_config" "$isolated_feed"

export DOTNET_CLI_HOME="$isolated_cli_home"
export NUGET_PACKAGES="$isolated_packages"

# The lock still governs Registry/Play/Run and remains byte-for-byte intact in
# the isolated feed. Engine Contracts is the candidate owned by this checkout,
# so pack that exact commit separately and label it as candidate evidence. Its
# deterministic prerelease version sorts above the locked package minimum while
# remaining unmistakably non-release evidence. This keeps new Application code
# from compiling against the older locked baseline without suppressing NU1605
# or pretending that current source has already been published.
candidate_recipe_commit="$(git -C "$consumer_root" rev-parse HEAD)"
missing_local_project="$temporary_root/no-local-contracts-project.csproj"
candidate_origin="$(git -C "$repo_root" remote get-url origin)"
if [[ "$candidate_origin" != "$candidate_repository" \
   && "$candidate_origin" != "${candidate_repository%.git}" ]]; then
  echo "candidate Engine Contracts origin mismatch: $candidate_origin" >&2
  exit 1
fi

dotnet pack "$consumer_root/Chummer.Contracts/Chummer.Contracts.csproj" \
  --configuration Release \
  --nologo \
  -m:1 \
  -p:PackageVersion="$candidate_version" \
  -p:Version="$candidate_version" \
  -p:RepositoryCommit="$runtime_source_commit" \
  -p:SourceRevisionId="$runtime_source_commit" \
  -p:RepositoryUrl="$candidate_repository" \
  -p:PublishRepositoryUrl=true \
  -p:ContinuousIntegrationBuild=true \
  -p:UseSharedCompilation=false \
  -p:RuntimeIdentifiers=linux-x64 \
  -p:RestoreConfigFile="$nuget_config" \
  -p:RestorePackagesPath="$isolated_packages" \
  --output "$isolated_feed"

python3 - \
  "$bootstrap_script" \
  "$isolated_feed" \
  "$candidate_inventory_name" \
  "$candidate_id" \
  "$candidate_version" \
  "$candidate_repository" \
  "$runtime_source_commit" \
  "$candidate_recipe_commit" <<'PY'
import hashlib
import importlib.util
import sys
from pathlib import Path

(
    bootstrap_path,
    feed,
    inventory_name,
    package_id,
    version,
    repository,
    source_commit,
    recipe_commit,
) = sys.argv[1:9]
bootstrap_path = Path(bootstrap_path)
feed = Path(feed)
module_spec = importlib.util.spec_from_file_location(
    "candidate_engine_contract_package_plane",
    bootstrap_path,
)
if module_spec is None or module_spec.loader is None:
    raise SystemExit("unable to load owner-contract package validator")
module = importlib.util.module_from_spec(module_spec)
sys.modules[module_spec.name] = module
module_spec.loader.exec_module(module)

package_spec = module.PackageSpec(
    package_id,
    repository,
    source_commit,
    "current-core-checkout",
    "Chummer.Contracts/Chummer.Contracts.csproj",
)
package_path = module.validate_package(feed, package_spec, version)
module.canonicalize_nupkg(package_path)
module.validate_package(feed, package_spec, version)
package_bytes = package_path.read_bytes()
inventory = {
    "contract": "chummer-core.candidate-engine-contract-package-inventory/v2",
    "role": "current_core_candidate",
    "runtime_source_commit": source_commit,
    "package_recipe_commit": recipe_commit,
    "package": {
        "id": package_id,
        "version": version,
        "repository": repository,
        "commit": source_commit,
        "project": "Chummer.Contracts/Chummer.Contracts.csproj",
        "file_name": package_path.name,
        "sha256": hashlib.sha256(package_bytes).hexdigest(),
        "size_bytes": len(package_bytes),
    },
}
module._atomic_write_json(feed / inventory_name, inventory)
print(
    "candidate-engine-contract-package: ok "
    f"({package_id} {version} from {source_commit}; recipe {recipe_commit}; "
    f"sha256 {inventory['package']['sha256']})"
)
PY

runtime_properties=(
  "-p:ChummerLocalContractsProject=$missing_local_project"
  "-p:UseChummerEngineContractsLocalFeed=false"
  "-p:RestoreAdditionalProjectSources="
  "-p:ChummerEngineContractsPackageVersion=$candidate_version"
  "-p:ChummerOwnerContractsPackageVersion=$locked_version"
  "-p:RuntimeIdentifiers=linux-x64"
  "-p:UseSharedCompilation=false"
  "-p:ChummerRuntimePackagePlane=true"
  "-p:RestoreConfigFile=$nuget_config"
  "-p:RestorePackagesPath=$isolated_packages"
)

# Pack every non-leaf runtime project separately. Project references remain
# compile-time references but become exact candidate package dependencies in
# each nuspec; no package is permitted to embed another project's assembly.
runtime_pack_rows="$temporary_root/runtime-pack-rows.tsv"
# A process substitution hides a failed authority check from set -e.
python3 "$runtime_plane_script" \
  --repo-root "$repo_root" \
  --lock "$runtime_lock_path" \
  --print-pack-rows >"$runtime_pack_rows"

while IFS=$'\t' read -r package_id project_path; do
  case "$package_id" in
    "$candidate_id"|"$candidate_runtime_id") continue ;;
  esac
  dotnet pack "$consumer_root/$project_path" \
    --configuration Release \
    --nologo \
    -m:1 \
    -p:PackageVersion="$candidate_version" \
    -p:Version="$candidate_version" \
    -p:RepositoryCommit="$runtime_source_commit" \
    -p:SourceRevisionId="$runtime_source_commit" \
    -p:RepositoryUrl="$candidate_repository" \
    -p:PublishRepositoryUrl=true \
    -p:ContinuousIntegrationBuild=true \
    "${runtime_properties[@]}" \
    --output "$isolated_feed"
done <"$runtime_pack_rows"

dotnet restore "$consumer_root/Chummer.GmCharacterEdits/Chummer.GmCharacterEdits.csproj" \
  --configfile "$nuget_config" \
  --packages "$isolated_packages" \
  --no-cache \
  --nologo \
  -m:1 \
  "${runtime_properties[@]}"

dotnet pack "$consumer_root/Chummer.GmCharacterEdits/Chummer.GmCharacterEdits.csproj" \
  --configuration Release \
  --no-restore \
  --nologo \
  -m:1 \
  -p:PackageVersion="$candidate_version" \
  -p:Version="$candidate_version" \
  -p:RepositoryCommit="$runtime_source_commit" \
  -p:SourceRevisionId="$runtime_source_commit" \
  -p:RepositoryUrl="$candidate_repository" \
  -p:PublishRepositoryUrl=true \
  -p:ContinuousIntegrationBuild=true \
  "${runtime_properties[@]}" \
  --output "$isolated_feed"

python3 - \
  "$bootstrap_script" \
  "$isolated_feed" \
  "$candidate_runtime_inventory_name" \
  "$candidate_runtime_id" \
  "$candidate_version" \
  "$candidate_repository" \
  "$runtime_source_commit" \
  "$candidate_recipe_commit" \
  "$locked_version" <<'PY'
import hashlib
import importlib.util
import json
import re
import sys
import xml.etree.ElementTree as ET
import zipfile
from pathlib import Path

(
    bootstrap_path,
    feed,
    inventory_name,
    package_id,
    version,
    repository,
    source_commit,
    recipe_commit,
    locked_version,
) = sys.argv[1:10]
bootstrap_path = Path(bootstrap_path)
feed = Path(feed)
spec = importlib.util.spec_from_file_location(
    "candidate_gm_runtime_package_plane",
    bootstrap_path,
)
if spec is None or spec.loader is None:
    raise SystemExit("unable to load owner-contract package canonicalizer")
module = importlib.util.module_from_spec(spec)
sys.modules[spec.name] = module
spec.loader.exec_module(module)

package_path = feed / f"{package_id}.{version}.nupkg"
module.canonicalize_nupkg(package_path)
expected_assemblies = {
    "lib/net10.0/Chummer.Application.dll",
    "lib/net10.0/Chummer.Engine.GmCharacterEdits.dll",
    "lib/net10.0/Chummer.Infrastructure.dll",
    "lib/net10.0/Chummer.Rulesets.Hosting.dll",
    "lib/net10.0/Chummer.Rulesets.Sr5.dll",
    "lib/net10.0/Chummer.Rulesets.Sr6.dll",
}
with zipfile.ZipFile(package_path) as archive:
    names = archive.namelist()
    if names != sorted(names, key=lambda value: (value.casefold(), value)) \
            or len(names) != len(set(names)):
        raise SystemExit("candidate GM runtime package layout is not canonical")
    observed_assemblies = {name for name in names if name.startswith("lib/")}
    if observed_assemblies != expected_assemblies:
        raise SystemExit(
            "candidate GM runtime assembly set mismatch: "
            + json.dumps(sorted(observed_assemblies))
        )
    allowed = {
        "_rels/.rels",
        f"{package_id}.nuspec",
        "[Content_Types].xml",
        *expected_assemblies,
    }
    unexpected = {
        name for name in names
        if name not in allowed
        and re.fullmatch(
            r"package/services/metadata/core-properties/[0-9a-f]{64}\.psmdcp",
            name,
        ) is None
    }
    if unexpected:
        raise SystemExit(
            "candidate GM runtime contains unapproved payloads: "
            + json.dumps(sorted(unexpected))
        )
    root = ET.fromstring(archive.read(f"{package_id}.nuspec"))
    local = lambda tag: tag.rsplit("}", 1)[-1]
    values = {
        local(element.tag): (element.text or "").strip()
        for element in root.iter()
        if local(element.tag) in {"id", "version"}
    }
    if values != {"id": package_id, "version": version}:
        raise SystemExit("candidate GM runtime nuspec identity mismatch")
    repositories = [
        element for element in root.iter() if local(element.tag) == "repository"
    ]
    if len(repositories) != 1 or (
        repositories[0].get("url"), repositories[0].get("commit")
    ) != (repository, source_commit):
        raise SystemExit("candidate GM runtime source provenance mismatch")
    dependencies = {
        ((element.get("id") or "").strip(), (element.get("version") or "").strip())
        for element in root.iter()
        if local(element.tag) == "dependency"
        and (element.get("id") or "").startswith("Chummer.")
    }
    expected_dependencies = {
        ("Chummer.Application", version),
        ("Chummer.Engine.Contracts", version),
        ("Chummer.Hub.Registry.Contracts", locked_version),
        ("Chummer.Infrastructure", version),
        ("Chummer.Rulesets.Hosting", version),
        ("Chummer.Rulesets.Sr5", version),
        ("Chummer.Rulesets.Sr6", version),
        ("Chummer.Run.Contracts", locked_version),
    }
    if dependencies != expected_dependencies:
        raise SystemExit(
            "candidate GM runtime dependency mismatch: "
            + json.dumps(sorted(dependencies))
        )

package_bytes = package_path.read_bytes()
inventory = {
    "contract": "chummer-core.candidate-gm-edit-runtime-package-inventory/v2",
    "role": "current_core_candidate",
    "runtime_source_commit": source_commit,
    "package_recipe_commit": recipe_commit,
    "package": {
        "id": package_id,
        "version": version,
        "repository": repository,
        "commit": source_commit,
        "project": "Chummer.GmCharacterEdits/Chummer.GmCharacterEdits.csproj",
        "file_name": package_path.name,
        "sha256": hashlib.sha256(package_bytes).hexdigest(),
        "size_bytes": len(package_bytes),
        "runtime_assemblies": sorted(expected_assemblies),
    },
}
module._atomic_write_json(feed / inventory_name, inventory)
print(
    "candidate-gm-edit-runtime-package: ok "
    f"({package_id} {version} from {source_commit}; recipe {recipe_commit}; "
    f"sha256 {inventory['package']['sha256']})"
)
PY

python3 "$consumer_root/scripts/ai/runtime-package-plane.py" \
  --repo-root "$consumer_root" \
  --lock "$consumer_root/eng/runtime-package-plane.lock.json" \
  --feed "$isolated_feed" \
  --canonicalize-and-write-inventory

runtime_consumer_root="$temporary_root/gm-runtime-consumer"
mkdir -p "$runtime_consumer_root"
cat >"$runtime_consumer_root/GmRuntimeConsumer.csproj" <<EOF
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="$candidate_id" Version="$candidate_version" />
    <PackageReference Include="$candidate_runtime_id" Version="$candidate_version" />
    <PackageReference Include="Chummer.Rulesets.Sr4" Version="$candidate_version" />
  </ItemGroup>
</Project>
EOF
cat >"$runtime_consumer_root/BoundaryProbe.cs" <<'EOF'
using System.Reflection;
using Chummer.Application.Characters;
using Chummer.Application.Explain;
using Chummer.Application.LifeModules;
using Chummer.Application.Owners;
using Chummer.Application.Workspaces;
using Chummer.Contracts.BuildGhost;
using Chummer.Contracts.Characters;
using Chummer.Contracts.LifeModules;
using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Chummer.Engine.GmCharacterEdits;
using Chummer.Infrastructure.Explain;
using Chummer.Infrastructure.Owners;
using Chummer.Infrastructure.Workspaces;
using Chummer.Infrastructure.Xml;

namespace GmRuntimeConsumer;

public static class BoundaryProbe
{
    // RepositoryCommit in the nuspec does not set the assembly's informational
    // version. The SDK otherwise embeds the recipe HEAD (including ephemeral
    // PR merge commits), changing DLL/package bytes for identical runtime input.
    // Inspect the actual package assemblies, not generated AssemblyInfo source.
    public static int Main(string[] args)
    {
        if (args.Length != 2)
        {
            Console.Error.WriteLine("Expected candidate version and semantic source commit.");
            return 2;
        }
        string expected = args[0] + "+" + args[1];
        string[] assemblies =
        [
            "Chummer.Engine.Contracts", "Chummer.Application", "Chummer.Infrastructure",
            "Chummer.Rulesets.Hosting", "Chummer.Rulesets.Sr4", "Chummer.Rulesets.Sr5",
            "Chummer.Rulesets.Sr6", "Chummer.Engine.GmCharacterEdits"
        ];
        foreach (string name in assemblies)
        {
            Assembly assembly = Assembly.Load(new AssemblyName(name));
            string? actual = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.Equals(actual, expected, StringComparison.Ordinal))
            {
                Console.Error.WriteLine($"{name}: assembly semantic source mismatch: {actual}");
                return 1;
            }
        }
        Console.WriteLine("package-assembly-semantic-source: pass (8 assemblies)");
        return 0;
    }

    public static Type ContractType => typeof(ICoreGmCharacterEditGateway);

    public static Type FactoryType => typeof(CoreGmCharacterEditGatewayFactory);

    public static WorkspaceLocalAdoptionReview? ReviewLocalRunner(
        IWorkspaceStore store, IOwnerContextAccessor owners, OwnerContextStamp owner,
        CharacterWorkspaceId workspace)
        => new WorkspaceLocalAdoptionService(store, owners).Review(owner, workspace);

    public static WorkspaceLocalAdoptionResult ConfirmLocalRunner(
        WorkspaceLocalAdoptionService service, OwnerContextStamp owner,
        WorkspaceLocalAdoptionReview review)
        => service.Confirm(owner, review, explicitlyConfirmed: true);

    public static LifeModuleOriginDossierResult<LifeModuleOriginDossierDraftCheckpoint> AdoptLocalOrigin(
        IOwnerBoundLifeModuleOriginService service, OwnerContextStamp owner,
        LifeModuleOriginDossierDraftCheckpoint checkpoint)
        => service.AdoptLocalCheckpoint(owner, checkpoint);

    public static CharacterCreationTalentRestrictionSelection SelectTalentCategories(
        string spellCategory, string spiritSourceId)
        => new(spellCategory, spiritSourceId);

    public static IReadOnlyList<CharacterCreationTalentSpiritCategory> TalentSpiritChoices(
        CharacterCreationTalentRestrictionCatalog catalog)
        => catalog.SpiritCategories;

    // Compile the actual phone-facing contracts from packages, without source
    // siblings. These signatures are not a device or provider execution claim.
    public static CharacterCreationFoundationResult<CharacterCreationFoundationFinalizationPreview> PreviewLifeModules(
        IOwnerBoundCharacterCreationLifeModuleFinalizationService service,
        OwnerContextStamp owner, CharacterCreationFoundationFinalizationPreviewRequest request)
        => service.Preview(owner, request);

    public static CharacterCreationFoundationResult<CharacterCreationFoundationFinalizationReceipt> ConfirmLifeModules(
        IOwnerBoundCharacterCreationLifeModuleFinalizationService service,
        OwnerContextStamp owner, CharacterCreationFoundationFinalizationConfirmRequest request)
        => service.Confirm(owner, request);

    public static CharacterCreationFoundationResult<CharacterCreationLifeModuleJourneyState> LoadJourney(
        IOwnerBoundCharacterCreationLifeModuleJourneyService service, OwnerContextStamp owner,
        CharacterCreationFoundationLoadRequest request) => service.LoadJourney(owner, request);

    public static CharacterCreationFoundationResult<CharacterCreationLifeModulePreview> PreviewJourneyModule(
        IOwnerBoundCharacterCreationLifeModuleJourneyService service, OwnerContextStamp owner,
        CharacterCreationLifeModulePreviewRequest request) => service.PreviewModule(owner, request);

    public static CharacterCreationFoundationResult<CharacterCreationLifeModuleApplyReceipt> ConfirmJourneyModule(
        IOwnerBoundCharacterCreationLifeModuleJourneyService service, OwnerContextStamp owner,
        CharacterCreationLifeModuleConfirmRequest request) => service.ConfirmModule(owner, request);

    public static CharacterCreationFoundationResult<CharacterCreationLifeModuleFinishPreview> PreviewJourneyFinish(
        IOwnerBoundCharacterCreationLifeModuleJourneyService service, OwnerContextStamp owner,
        CharacterCreationLifeModuleFinishRequest request) => service.PreviewFinishSelection(owner, request);

    public static CharacterCreationFoundationResult<CharacterCreationLifeModuleFinishReceipt> ConfirmJourneyFinish(
        IOwnerBoundCharacterCreationLifeModuleJourneyService service, OwnerContextStamp owner,
        CharacterCreationLifeModuleFinishConfirmRequest request) => service.ConfirmFinishSelection(owner, request);

    public static Type OwnerJourneyImplementation => typeof(OwnerBoundCharacterCreationLifeModuleJourneyService);

    public static LifeModuleOriginDossierResult<OriginStoryArcSeed> ReadRetainedLifeModuleBook(
        IOwnerBoundLifeModuleBookService service, OwnerContextStamp owner,
        CharacterWorkspaceId workspaceId, long revision, long savedRevision)
        => service.Load(owner, workspaceId, revision, savedRevision);

    public static LifeModuleOriginDossierResult<LifeModuleDecisionAvailabilitySnapshot> ReadLifeModuleAvailability(
        IOwnerBoundLifeModuleAvailabilityService service, OwnerContextStamp owner,
        LifeModuleDecisionAvailabilityRequest request)
        => service.LoadAvailability(owner, request);

    public static CharacterCreationFoundationResult<Sr6CreationFinalizationReview> ReviewSr6Creation(
        ISr6CreationFoundationService service, OwnerContextStamp owner,
        Sr6CreationFoundationBinding binding)
        => service.ReviewFinalization(owner, binding);

    public static Type WorkspaceRuleQuestionImplementation => typeof(WorkspaceRuleQuestionService);

    public static Type WorkspaceRuleProviderAnswerImplementation => typeof(WorkspaceRuleProviderAnswerService);

    public static WorkspaceRuleQuestionResult ResolveWorkspaceRuleQuestion(
        IWorkspaceRuleQuestionService service,
        OwnerContextStamp owner,
        WorkspaceRuleQuestionRequest request)
        => service.Resolve(owner, request);

    public static BuildGhostProviderValidationResult ValidateWorkspaceRuleProviderAnswer(
        IWorkspaceRuleProviderAnswerService service,
        OwnerContextStamp owner,
        WorkspaceRuleQuestionRequest request,
        string requestId,
        BuildGhostProviderAnswer? answer)
        => service.Validate(owner, request, requestId, answer);

    public static string WorkspaceRuleProviderAnswerSchema
        => WorkspaceRuleQuestionSchemas.ProviderAnswerV1;

    // Compile the genuine request-private APIs from the eight packages. The
    // host must already authorize this nonlocal owner and selected continuation;
    // these signatures do not prove authentication, consent, or a Hub journey.
    public static RequestOwnerContextAccessor CreateRequestOwner(OwnerScope authorizedOwner)
        => new(authorizedOwner);

    public static bool AcquireRequestOwner(RequestOwnerContextAccessor authority,
        OwnerContextStamp expectedOwner, out IOwnerContextLease? lease)
        => authority.TryAcquire(expectedOwner, out lease);

    public static void EndRequestOwner(RequestOwnerContextAccessor authority)
        => authority.Dispose();

    public static PrivateWorkspaceRuleRuntimeFactory CreatePrivateRuntimeFactory(
        string privateScratchRoot, string baseDirectory, string currentDirectory,
        string? configuredAmendsPath, TimeProvider clock)
        => new(privateScratchRoot, baseDirectory, currentDirectory, configuredAmendsPath, clock);

    public static PrivateWorkspaceRuleRuntime RestorePrivateRuntime(
        PrivateWorkspaceRuleRuntimeFactory factory, OwnerScope authorizedOwner,
        ReadOnlyMemory<byte> completeContinuation, bool explicitlyConfirmed,
        CancellationToken cancellationToken)
        => factory.Create(authorizedOwner, completeContinuation, explicitlyConfirmed, cancellationToken);

    public static WorkspaceRuleQuestionResult ResolvePrivateRuntime(
        PrivateWorkspaceRuleRuntime runtime, OwnerContextStamp expectedOwner,
        WorkspaceRuleQuestionRequest request, CancellationToken cancellationToken)
        => runtime.Resolve(expectedOwner, request, cancellationToken);

    public static (OwnerContextStamp Owner, CharacterWorkspaceId WorkspaceId,
        long ContentRevision, long SavedRevision, WorkspaceContinuationRestoreReceipt Receipt)
        ObservePrivateRuntime(PrivateWorkspaceRuleRuntime runtime)
        => (runtime.OwnerStamp, runtime.WorkspaceId, runtime.ContentRevision,
            runtime.SavedRevision, runtime.RestoreReceipt);

    public static void EndPrivateRuntime(PrivateWorkspaceRuleRuntime runtime)
        => runtime.Dispose();

    // Compile the exact wizard boundary from packages, not sibling projects.
    // This proves exported type/member compatibility, not a device journey.
    public static ICharacterSourceDataResolverOperationScopeFactory SourceOperationFactory(
        FileSystemCharacterSourceDataResolver resolver) => resolver;

    public static bool ResolvePrerequisiteSourceInOperation(
        ICharacterSourceDataResolverOperationScopeFactory factory, string characterXml)
    {
        using ICharacterSourceDataResolverOperationScope scope = factory.CreateOperationScope();
        ICharacterSourceDataContext? context = scope.TryCreateContext(characterXml);
        return context is not null
            && context.TryResolveCreationPrerequisiteAuthority(out CharacterCreationPrerequisiteAuthority authority)
            && authority.IsAuthoritative;
    }

    public static ICharacterCreationSkillsReReviewService SkillsReview(
        CharacterCreationSkillsService service) => service;

    public static CharacterCreationFoundationResult<CharacterCreationSkillsReceipt> ConfirmSkillsReview(
        ICharacterCreationSkillsReReviewService service,
        CharacterCreationSkillsReReviewConfirmRequest request) => service.ConfirmReReview(request);

    public static bool RequiresBothExplicitReviews(CharacterCreationSkillsReReviewConfirmRequest request)
        => request.ExplicitlyConfirmed && request.ExplicitlyReviewedChanges;

    public static ICharacterCareerReputationService CareerReputation(
        WorkspaceCharacterCareerReputationService service) => service;

    public static CharacterCareerReputationResult CommitReputation(
        ICharacterCareerReputationService service, CharacterCareerReputationCommand command,
        CancellationToken cancellationToken) => service.Commit(command, cancellationToken);

    public static CharacterCreationTalentSkillAccess? TalentAccess(CharacterCreationSkillsAuthority authority)
        => authority.TalentAccess;

    public static IOwnerBoundCharacterCreationBootstrapService OwnerBootstrap(
        OwnerBoundCharacterCreationBootstrapService service) => service;

    public static CharacterCreationBootstrapActivationAttempt CreateForOriginalOwner(
        IOwnerBoundCharacterCreationBootstrapService service, OwnerContextStamp originalOwner,
        CharacterCreationBootstrapRequest request) => service.CreateActivation(originalOwner, request);

    public static IOwnerBoundCharacterCreationContactsService OwnerContacts(
        OwnerBoundCharacterCreationContactsService service) => service;

    public static CharacterCreationContactResult<CharacterCreationContactReceipt> ConfirmForOriginalOwner(
        IOwnerBoundCharacterCreationContactsService service, OwnerContextStamp originalOwner,
        CharacterCreationContactConfirmRequest request) => service.Confirm(originalOwner, request);

    public static IOwnerBoundCharacterCreationLifestylesReader OwnerLifestyles(
        OwnerBoundCharacterCreationLifestylesReader reader) => reader;

    public static CharacterCreationLifestyleResult<CharacterCreationLifestylesState> LoadLifestylesForOriginalOwner(
        IOwnerBoundCharacterCreationLifestylesReader reader, OwnerContextStamp originalOwner,
        CharacterCreationLifestylesLoadRequest request) => reader.Load(originalOwner, request);

    public static IOwnerBoundCharacterCreationPrerequisiteService OwnerPrerequisite(
        OwnerBoundCharacterCreationPrerequisiteService service) => service;

    public static CharacterCreationFoundationResult<CharacterCreationPrerequisiteState> LoadPrerequisiteForOriginalOwner(
        IOwnerBoundCharacterCreationPrerequisiteService service, OwnerContextStamp owner,
        CharacterCreationPrerequisiteLoadRequest request) => service.Load(owner, request);

    public static CharacterCreationFoundationResult<CharacterCreationPrerequisitePreview> PreviewPrerequisiteForOriginalOwner(
        IOwnerBoundCharacterCreationPrerequisiteService service, OwnerContextStamp owner,
        CharacterCreationPrerequisitePreviewRequest request) => service.Preview(owner, request);

    public static CharacterCreationFoundationResult<CharacterCreationPrerequisiteReceipt> ConfirmPrerequisiteForOriginalOwner(
        IOwnerBoundCharacterCreationPrerequisiteService service, OwnerContextStamp owner,
        CharacterCreationPrerequisiteConfirmRequest request) => service.Confirm(owner, request);

    public static IOwnerBoundCharacterCreationFinalizationService OwnerFinalization(
        OwnerBoundCharacterCreationFinalizationService service) => service;

    public static CharacterCreationFinalizationResult<CharacterCreationFinalizationState> LoadFinalizationForOriginalOwner(
        IOwnerBoundCharacterCreationFinalizationService service, OwnerContextStamp owner,
        CharacterCreationFinalizationLoadRequest request) => service.Load(owner, request);

    public static CharacterCreationFinalizationResult<CharacterCreationFinalizationReview> ReviewFinalizationForOriginalOwner(
        IOwnerBoundCharacterCreationFinalizationService service, OwnerContextStamp owner,
        CharacterCreationFinalizationReviewRequest request) => service.Review(owner, request);

    public static CharacterCreationFinalizationResult<CharacterCreationFinalizationReceipt> ConfirmFinalizationForOriginalOwner(
        IOwnerBoundCharacterCreationFinalizationService service, OwnerContextStamp owner,
        CharacterCreationFinalizationConfirmRequest request) => service.Confirm(owner, request);

    public static CharacterCreationFinalizationResult<CharacterCreationFinalizationReceipt> LookupFinalizationForOriginalOwner(
        IOwnerBoundCharacterCreationFinalizationService service, OwnerContextStamp owner,
        CharacterCreationFinalizationReceiptLookupRequest request) => service.LookupReceipt(owner, request);

    public static OwnerContextStamp CaptureOriginalOwner(IOwnerContextLeaseAccessor authority)
        => authority.Capture();

    public static CommandResult<IReadOnlyList<WorkspaceStoreEntry>> InspectOriginalPartition(
        FileWorkspaceStore store, OwnerScope owner) => ((IWorkspaceStoreInventory)store).Inspect(owner);

    public static IOwnerScopedCharacterCreationBootstrapAtomicCreateCapability ScopedBootstrap(
        FileWorkspaceStore store) => store;

    public static IOwnerScopedWorkspaceAuxiliaryStateAtomicCommitCapability ScopedCommit(
        FileWorkspaceStore store) => store;

    // Full continuation is a reviewed Core transaction, not XML import or a
    // caller-supplied replacement. Compile its actual exported package seam.
    public static CommandResult<WorkspaceContinuationExport> ExportContinuation(
        WorkspaceContinuationExportService service, OwnerContextStamp originalOwner,
        CharacterWorkspaceId workspaceId) => service.Export(originalOwner, workspaceId);

    public static byte[] EncodeContinuation(WorkspaceContinuationExport continuation, int maximumBytes)
        => WorkspaceContinuationCodec.Encode(continuation, maximumBytes);

    public static WorkspaceContinuationRestoreReview ReviewContinuation(
        WorkspaceContinuationRestoreService service, OwnerContextStamp originalOwner,
        ReadOnlyMemory<byte> candidate) => service.Review(originalOwner, candidate);

    public static WorkspaceContinuationRestoreResult ConfirmContinuation(
        WorkspaceContinuationRestoreService service, WorkspaceContinuationRestoreReview review,
        bool explicitlyConfirmed, CancellationToken cancellationToken)
        => service.Confirm(review, explicitlyConfirmed, cancellationToken);

    public static WorkspaceContinuationRestoreResult RecoverContinuation(
        WorkspaceContinuationRestoreService service, OwnerContextStamp originalOwner,
        CharacterWorkspaceId workspaceId, Guid operationId, string admissionDigest)
        => service.Recover(originalOwner, workspaceId, operationId, admissionDigest);

    public static IWorkspaceContinuationReadCapability ContinuationRead(FileWorkspaceStore store) => store;

    public static IWorkspaceContinuationRestoreCapability ContinuationRestore(FileWorkspaceStore store) => store;
}
EOF

dotnet restore "$runtime_consumer_root/GmRuntimeConsumer.csproj" \
  --configfile "$nuget_config" \
  --packages "$isolated_packages" \
  --no-cache \
  --nologo \
  -m:1
dotnet build "$runtime_consumer_root/GmRuntimeConsumer.csproj" \
  --configuration Release \
  --no-restore \
  --nologo \
  -m:1 \
  -p:UseSharedCompilation=false

dotnet "$runtime_consumer_root/bin/Release/net10.0/GmRuntimeConsumer.dll" \
  "$candidate_version" "$runtime_source_commit"
if dotnet "$runtime_consumer_root/bin/Release/net10.0/GmRuntimeConsumer.dll" \
  "$candidate_version" "0000000000000000000000000000000000000000"; then
  echo "assembly metadata accepted a foreign semantic source" >&2
  exit 1
else
  metadata_rejection_status=$?
  if [[ "$metadata_rejection_status" != 1 ]]; then
    echo "unexpected assembly metadata rejection status: $metadata_rejection_status" >&2
    exit "$metadata_rejection_status"
  fi
fi

common_properties=(
  "-p:ChummerLocalContractsProject=$missing_local_project"
  "-p:UseChummerEngineContractsLocalFeed=false"
  "-p:RestoreAdditionalProjectSources="
  "-p:ChummerEngineContractsPackageVersion=$candidate_version"
  "-p:ChummerOwnerContractsPackageVersion=$locked_version"
  "-p:RuntimeIdentifiers=linux-x64"
  "-p:UseSharedCompilation=false"
)

dotnet restore "$consumer_root/Chummer.CoreEngine.sln" \
  --configfile "$nuget_config" \
  --packages "$isolated_packages" \
  --no-cache \
  -m:1 \
  "${common_properties[@]}"

dotnet build "$consumer_root/Chummer.CoreEngine.sln" \
  --configuration Release \
  --no-restore \
  --nologo \
  -m:1 \
  "${common_properties[@]}"

CHUMMER_CORE_ENGINE_TEST_FILTER=sr5-core-providers \
  dotnet "$consumer_root/Chummer.CoreEngine.Tests/bin/Release/net10.0/Chummer.CoreEngine.Tests.dll"

dotnet restore "$consumer_root/Chummer.Tests/Chummer.Tests.csproj" \
  --configfile "$nuget_config" \
  --packages "$isolated_packages" \
  --no-cache \
  -m:1 \
  -p:TargetFramework=net10.0 \
  "${common_properties[@]}"

local_owner_filter='FullyQualifiedName~Import_with_local_single_user_scope_routes_through_the_unscoped_store_lane|FullyQualifiedName~Import_with_blank_owner_scope_remains_rejected|FullyQualifiedName~Raw_local_single_user_owner_value_cannot_enter_the_trusted_local_lane|FullyQualifiedName~Import_with_named_owner_scopes_keeps_two_owner_and_local_lanes_isolated|FullyQualifiedName~Workspace_service_owner_scoped_sentinels_cannot_reach_local_state'
finalization_filter='FullyQualifiedName~CharacterCreationFinalizationServiceTests|FullyQualifiedName~OwnerBoundCharacterCreationFinalizationServiceTests'
prerequisite_filter='FullyQualifiedName~CharacterCreationPrerequisiteServiceTests|FullyQualifiedName~OwnerBoundCharacterCreationPrerequisiteServiceTests|FullyQualifiedName~CharacterCreationPrerequisiteDigestTests|FullyQualifiedName~CharacterCreationPriorityRacialTests'
source_input_filter='FullyQualifiedName~FileSystemCharacterSourceDataResolverTests|FullyQualifiedName~CareerCatalog1158'
private_runtime_filter='FullyQualifiedName~PrivateWorkspaceRuleRuntimeTests|FullyQualifiedName~RequestOwnerContextLifetimeTests'
career_magic_filter='FullyQualifiedName~CharacterAdeptPowerPointRulesTests|FullyQualifiedName~WorkspaceCharacterCareerPowerTests|FullyQualifiedName~CharacterCareerInitiationTests'
sr6_spell_runtime_filter='FullyQualifiedName~Sr6CreationFoundationTests.Spell_runtime_|FullyQualifiedName~Sr6CreationFoundationTests.Character_projection_keeps_spell_and_form_source_identity_without_invented_runtime_stats|FullyQualifiedName~Sr6CreationFoundationTests.Sr6_finalization_does_not_promote_unresolved_equipment_or_magical_tradition|FullyQualifiedName~Sr6CreationFoundationTests.Tradition_selection_resolves_magical_tradition_and_materializes|FullyQualifiedName~Sr6CreationFoundationTests.Spells_and_rituals_share_one_creation_pool_save_and_cold_reopen|FullyQualifiedName~Sr6CreationFoundationTests.Spell_freeze_is_detached_canonical_and_redigested_forgery_is_not_authority'
portable_workspace_filter='FullyQualifiedName~Chummer.Tests.WorkspaceServiceTests.Export_import_|FullyQualifiedName~Chummer.Tests.WorkspaceServiceTests.Portable_envelope_dispatch_preserves_sr6_hero_lab_json_import|FullyQualifiedName~Chummer.Tests.WorkspaceServiceTests.Export_builds_receipt_from_ruleset_codec_sections|FullyQualifiedName~Chummer.Tests.WorkspaceServiceTests.Export_marks_bounded_loss_when_portable_sections_are_missing|FullyQualifiedName~Chummer.Tests.WorkspaceServiceTests.Import_json_marks_portable_dossier_review_posture|FullyQualifiedName~Chummer.Tests.WorkspaceServiceTests.Import_get_profile_update_and_save_roundtrip|FullyQualifiedName~Chummer.Tests.WorkspaceServiceTests.Import_accepts_xml_with_utf8_bom_prefix|FullyQualifiedName~Chummer.Tests.WorkspaceServiceTests.Import_with_owner_scope_routes_create_through_owner_scoped_store|FullyQualifiedName~Chummer.Tests.WorkspaceServiceTests.Import_does_not_create_workspace_when_summary_parse_fails'
natural_recovery_filter='FullyQualifiedName~CharacterSr5NaturalRecoveryTransactionTests'
dotnet test "$consumer_root/Chummer.Tests/Chummer.Tests.csproj" \
  --configuration Release \
  --framework net10.0 \
  --no-restore \
  --nologo \
  -m:1 \
  --filter "$local_owner_filter|$finalization_filter|$prerequisite_filter|$source_input_filter|$private_runtime_filter|$career_magic_filter|$sr6_spell_runtime_filter|$portable_workspace_filter|$natural_recovery_filter|FullyQualifiedName~WorkspaceContinuation|FullyQualifiedName~WorkspaceImported|FullyQualifiedName~WorkspaceLocalHistoryStoreTests" \
  --logger 'console;verbosity=normal' \
  "${common_properties[@]}"

# Execute the actual owner/store regressions in the same isolated checkout.
# These are managed source tests, separate from the package-only API probe.
owner_probe_project="$consumer_root/FocusedTests/CreationOwnerAdmission/CreationOwnerAdmission.FocusedTests.csproj"
dotnet restore "$owner_probe_project" \
  --configfile "$nuget_config" --packages "$isolated_packages" --no-cache -m:1 \
  "${common_properties[@]}"
for owner_probe in admission scoped inventory; do
  owner_probe_scoped=false
  owner_probe_inventory=false
  [[ "$owner_probe" != scoped ]] || owner_probe_scoped=true
  [[ "$owner_probe" != inventory ]] || owner_probe_inventory=true
  dotnet build "$owner_probe_project" --configuration Release --no-restore --nologo -m:1 \
    -p:RunLegacyProbe=false "-p:RunScopedStoreProbe=$owner_probe_scoped" \
    "-p:RunInventoryProbe=$owner_probe_inventory" "${common_properties[@]}"
  dotnet "$consumer_root/FocusedTests/CreationOwnerAdmission/bin/Release/net10.0/CreationOwnerAdmission.FocusedTests.dll" \
    --core-root "$consumer_root"
done

# Nothing after this point may alter package bytes. Revalidate all eight exact
# packages and their unified inventory after every restore/build/test graph.
python3 "$consumer_root/scripts/ai/runtime-package-plane.py" \
  --repo-root "$consumer_root" \
  --lock "$consumer_root/eng/runtime-package-plane.lock.json" \
  --feed "$isolated_feed" \
  --validate-feed

python3 - \
  "$consumer_root" \
  "$isolated_packages" \
  "$lock_path" \
  "$isolated_feed/$inventory_name" \
  "$isolated_feed/$candidate_inventory_name" \
  "$isolated_feed/$candidate_runtime_inventory_name" \
  "$isolated_feed/$runtime_inventory_name" \
  "$runtime_consumer_root/obj/project.assets.json" \
  "$isolated_feed" \
  "$receipt_path" \
  "$candidate_version" \
  "$runtime_source_commit" "$source_mode" <<'PY'
import hashlib
import json
import subprocess
import sys
from datetime import datetime, timezone
from pathlib import Path

(
    consumer_root,
    package_root,
    lock_path,
    inventory_path,
    candidate_inventory_path,
    candidate_runtime_inventory_path,
    runtime_inventory_path,
    runtime_consumer_assets_path,
    isolated_feed,
    receipt_path,
) = map(Path, sys.argv[1:11])
# Consume the same locked authority used by the pack invocations, never derive
# expected identity from the candidate inventories being checked.
expected_candidate_version, expected_runtime_source_commit = sys.argv[11:13]
source_mode = sys.argv[13]
source_mappings = {
    "declared-source": "https://api.nuget.org/v3/index.json",
    "offline": "offline-packages",
}
if source_mode not in source_mappings:
    raise SystemExit("unsupported package-plane source mode")
expected_package_root = package_root.resolve()
asset_files = sorted(consumer_root.glob("**/obj/project.assets.json"))
if not asset_files:
    raise SystemExit("no project.assets.json files were produced")
observed_libraries = set()
observed_owner_types = {}
owner_ids = {
    "Chummer.Engine.Contracts",
    "Chummer.Hub.Registry.Contracts",
    "Chummer.Play.Contracts",
    "Chummer.Run.Contracts",
}
for asset_file in asset_files:
    payload = json.loads(asset_file.read_text(encoding="utf-8"))
    package_folders = list((payload.get("packageFolders") or {}).keys())
    if len(package_folders) != 1 or Path(package_folders[0]).resolve() != expected_package_root:
        raise SystemExit(f"ambient NuGet package root detected in {asset_file}: {package_folders}")
    libraries = payload.get("libraries") or {}
    observed_libraries.update(libraries)
    for identity, details in libraries.items():
        if identity.split("/", 1)[0] in owner_ids:
            observed_owner_types.setdefault(identity, set()).add(details.get("type"))

lock_bytes = lock_path.read_bytes()
lock = json.loads(lock_bytes)
inventory_bytes = inventory_path.read_bytes()
inventory = json.loads(inventory_bytes)
candidate_inventory_bytes = candidate_inventory_path.read_bytes()
candidate_inventory = json.loads(candidate_inventory_bytes)
candidate_runtime_inventory_bytes = candidate_runtime_inventory_path.read_bytes()
candidate_runtime_inventory = json.loads(candidate_runtime_inventory_bytes)
runtime_inventory_bytes = runtime_inventory_path.read_bytes()
runtime_inventory = json.loads(runtime_inventory_bytes)
version = lock["package_version"]
candidate = candidate_inventory["package"]
commit = subprocess.check_output(
    ["git", "-C", str(consumer_root), "rev-parse", "HEAD"], text=True
).strip()
if candidate_inventory.get("contract") != "chummer-core.candidate-engine-contract-package-inventory/v2":
    raise SystemExit("candidate Engine Contracts inventory contract is invalid")
if candidate_inventory.get("role") != "current_core_candidate":
    raise SystemExit("candidate Engine Contracts inventory role is invalid")
if (
    candidate.get("id") != "Chummer.Engine.Contracts"
    or candidate.get("version") != expected_candidate_version
):
    raise SystemExit("candidate Engine Contracts identity is invalid")
expected_candidate_metadata = {
    "repository": "https://github.com/ArchonMegalon/chummer6-core.git",
    "commit": expected_runtime_source_commit,
    "project": "Chummer.Contracts/Chummer.Contracts.csproj",
    "file_name": f"Chummer.Engine.Contracts.{expected_candidate_version}.nupkg",
}
for key, expected in expected_candidate_metadata.items():
    if candidate.get(key) != expected:
        raise SystemExit(
            f"candidate Engine Contracts {key} mismatch: {candidate.get(key)!r}"
        )
if (
    candidate_inventory.get("runtime_source_commit")
    != expected_runtime_source_commit
    or candidate_inventory.get("package_recipe_commit") != commit
):
    raise SystemExit("candidate Engine Contracts inventory authority is invalid")
candidate_path = isolated_feed / candidate["file_name"]
candidate_bytes = candidate_path.read_bytes()
if len(candidate_bytes) != candidate.get("size_bytes"):
    raise SystemExit("candidate Engine Contracts byte size does not match its inventory")
if hashlib.sha256(candidate_bytes).hexdigest() != candidate.get("sha256"):
    raise SystemExit("candidate Engine Contracts digest does not match its inventory")

runtime_candidate = candidate_runtime_inventory["package"]
if (
    candidate_runtime_inventory.get("contract")
    != "chummer-core.candidate-gm-edit-runtime-package-inventory/v2"
    or candidate_runtime_inventory.get("role") != "current_core_candidate"
    or candidate_runtime_inventory.get("runtime_source_commit")
    != expected_runtime_source_commit
    or candidate_runtime_inventory.get("package_recipe_commit") != commit
):
    raise SystemExit("candidate GM edit runtime inventory authority is invalid")
expected_runtime_metadata = {
    "id": "Chummer.Engine.GmCharacterEdits",
    "version": expected_candidate_version,
    "repository": "https://github.com/ArchonMegalon/chummer6-core.git",
    "commit": expected_runtime_source_commit,
    "project": "Chummer.GmCharacterEdits/Chummer.GmCharacterEdits.csproj",
    "file_name": f"Chummer.Engine.GmCharacterEdits.{expected_candidate_version}.nupkg",
}
for key, expected in expected_runtime_metadata.items():
    if runtime_candidate.get(key) != expected:
        raise SystemExit(
            f"candidate GM edit runtime {key} mismatch: {runtime_candidate.get(key)!r}"
        )
runtime_candidate_path = isolated_feed / runtime_candidate["file_name"]
runtime_candidate_bytes = runtime_candidate_path.read_bytes()
if len(runtime_candidate_bytes) != runtime_candidate.get("size_bytes"):
    raise SystemExit("candidate GM edit runtime byte size does not match its inventory")
if hashlib.sha256(runtime_candidate_bytes).hexdigest() != runtime_candidate.get("sha256"):
    raise SystemExit("candidate GM edit runtime digest does not match its inventory")
if (
    runtime_inventory.get("contract") != "chummer-core.runtime-package-inventory/v1"
    or runtime_inventory.get("package_version") != expected_candidate_version
    or runtime_inventory.get("runtime_source_commit")
    != expected_runtime_source_commit
    or runtime_inventory.get("package_recipe_commit") != commit
):
    raise SystemExit("unified runtime package inventory authority is invalid")
runtime_rows = runtime_inventory.get("packages")
if not isinstance(runtime_rows, list) or len(runtime_rows) != 8:
    raise SystemExit("unified runtime package inventory must bind exactly eight packages")
for row in runtime_rows:
    matches = [
        path
        for path in isolated_feed.iterdir()
        if path.name.casefold() == row["file_name"].casefold()
    ]
    if len(matches) != 1 or matches[0].is_symlink() or not matches[0].is_file():
        raise SystemExit(f"runtime package byte authority is ambiguous: {row['id']}")
    package_bytes = matches[0].read_bytes()
    if (
        matches[0].name != row["file_name"]
        or len(package_bytes) != row["size_bytes"]
        or hashlib.sha256(package_bytes).hexdigest() != row["sha256"]
    ):
        raise SystemExit(f"runtime package bytes changed after final validation: {row['id']}")
runtime_assets = json.loads(runtime_consumer_assets_path.read_text(encoding="utf-8"))
runtime_package_folders = list((runtime_assets.get("packageFolders") or {}).keys())
if (
    len(runtime_package_folders) != 1
    or Path(runtime_package_folders[0]).resolve() != expected_package_root
):
    raise SystemExit("GM edit runtime consumer used an ambient package cache")
runtime_libraries = runtime_assets.get("libraries") or {}
runtime_identities = {
    f"{row['id']}/{row['version']}" for row in runtime_rows
}
for identity in sorted(runtime_identities | {
    f"Chummer.Hub.Registry.Contracts/{version}",
    f"Chummer.Run.Contracts/{version}",
}):
    metadata = runtime_libraries.get(identity)
    if not isinstance(metadata, dict) or metadata.get("type") != "package":
        raise SystemExit(f"GM edit runtime consumer did not use locked package {identity}")
for log in runtime_assets.get("logs") or []:
    if log.get("code") == "NU1605" or str(log.get("level", "")).lower() == "error":
        raise SystemExit(f"GM edit runtime consumer restore error: {log}")

expected_owner_identities = {f"{candidate['id']}/{candidate['version']}"}
for row in lock["packages"]:
    if row["id"] == "Chummer.Engine.Contracts":
        continue
    identity = f"{row['id']}/{version}"
    if identity not in observed_libraries:
        raise SystemExit(f"locked package was not restored: {identity}")
    expected_owner_identities.add(identity)
observed_owner_identities = set(observed_owner_types)
if observed_owner_identities != expected_owner_identities:
    raise SystemExit(
        "isolated owner-contract selection mismatch: "
        f"expected {sorted(expected_owner_identities)}, "
        f"observed {sorted(observed_owner_identities)}"
    )
for identity, observed_types in observed_owner_types.items():
    if observed_types != {"package"}:
        raise SystemExit(
            f"isolated owner contract was not package-backed: {identity} -> "
            f"{sorted(str(value) for value in observed_types)}"
        )
locked_packages = []
resolved_packages = [dict(row, role="current_core_runtime_candidate") for row in runtime_rows]
for row in inventory["packages"]:
    is_engine_baseline = row["id"] == "Chummer.Engine.Contracts"
    locked_packages.append(
        {
            "id": row["id"],
            "version": row["version"],
            "sha256": row["sha256"],
            "size_bytes": row["size_bytes"],
            "role": (
                "locked_engine_baseline_not_selected"
                if is_engine_baseline
                else "locked_owner_dependency"
            ),
        }
    )
    if not is_engine_baseline:
        resolved_packages.append(
            {
                "id": row["id"],
                "version": row["version"],
                "sha256": row["sha256"],
                "size_bytes": row["size_bytes"],
                "role": "locked_owner_dependency",
            }
        )

receipt = {
    "contract": "chummer-core.no-siblings-package-plane/v3",
    "generated_at_utc": datetime.now(timezone.utc).replace(microsecond=0).isoformat().replace("+00:00", "Z"),
    "status": "pass",
    "core_commit": commit,
    "package_plane_lock_sha256": hashlib.sha256(lock_bytes).hexdigest(),
    "package_inventory_sha256": hashlib.sha256(inventory_bytes).hexdigest(),
    "candidate_package_inventory_sha256": hashlib.sha256(candidate_inventory_bytes).hexdigest(),
    "candidate_runtime_package_inventory_sha256": hashlib.sha256(candidate_runtime_inventory_bytes).hexdigest(),
    "runtime_package_inventory_sha256": hashlib.sha256(runtime_inventory_bytes).hexdigest(),
    "runtime_package_plane_lock_sha256": runtime_inventory["package_plane_lock_sha256"],
    "runtime_source_commit": runtime_inventory["runtime_source_commit"],
    "package_recipe_commit": runtime_inventory["package_recipe_commit"],
    "package_version": version,
    "candidate_package_version": candidate["version"],
    "locked_packages": locked_packages,
    "resolved_owner_contracts": resolved_packages,
    "no_sibling_directories": True,
    "isolated_package_cache": True,
    "package_source_mapping": {
        "Chummer.*": "locked-owner-contracts",
        "other": source_mappings[source_mode],
    },
    "normal_local_engine_dependency_graph": "pass",
    "build": "pass",
    "package_plane_runtime_test": "pass",
    "local_owner_isolation_tests": "pass",
    "candidate_engine_contract_pack": "pass",
    "candidate_gm_edit_runtime_pack": "pass",
    "candidate_gm_edit_runtime_consumer": "pass",
    "eight_package_runtime_plane": "pass",
}
receipt_path.parent.mkdir(parents=True, exist_ok=True)
receipt_path.write_text(json.dumps(receipt, indent=2) + "\n", encoding="utf-8")
print(f"no-siblings-package-plane: ok ({len(asset_files)} assets files)")
print(f"receipt: {receipt_path}")
PY

if [[ -n "${CHUMMER_RUNTIME_PACKAGE_EXPORT_DIR:-}" ]]; then
  python3 "$consumer_root/scripts/ai/runtime-package-plane.py" \
    --repo-root "$consumer_root" \
    --lock "$consumer_root/eng/runtime-package-plane.lock.json" \
    --feed "$isolated_feed" \
    --receipt "$receipt_path" \
    --export-dir "$CHUMMER_RUNTIME_PACKAGE_EXPORT_DIR" \
    --export-bundle
fi
