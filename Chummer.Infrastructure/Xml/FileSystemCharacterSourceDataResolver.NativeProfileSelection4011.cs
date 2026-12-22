using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;

namespace Chummer.Infrastructure.Xml;

public sealed partial class FileSystemCharacterSourceDataResolver
{
    private sealed partial class RuleSourceAccounting
    {
        internal object? ExecuteNativeProfileSelection4011(SourceDataContext context, XElement profile,
            CharacterCreationPrerequisiteAuthority authority, CharacterCreationRuleSourceScopeInvocation invocation)
        {
            if (!CapturePurchases || !captureCompleteSkillCaps || invocation.CaptureDigest != captureDigest
                || inputs.ProfileId != NativeSr5CreationProfiles.Priority || inputs.SelectionInputs.Count != 1
                || !ReferenceEquals(context.SourceInputs.Accounting, this)
                || !context.SourceInputs.HasImmutableRetainedInputs7956) return null;
            try
            {
                using var read = context.SourceInputs.Enter();
                if (!context.MatchesRetainedSelection(inputs)
                    || !context.TryResolveCreationEffectivePolicy(out var policy) || policy is null
                    || policy.PolicyDigest != inputs.PolicyDigest) return null;
                return context.ExecuteNativeProfileSelection4011(inputs, profile, authority, invocation);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException
                or InvalidDataException or InvalidOperationException or ArgumentException
                or OverflowException or System.Xml.XmlException)
            {
                // Missing retained observations are unknown, never an empty selection.
                return null;
            }
        }
    }

    private sealed partial class SourceDataContext
    {
        internal object? ExecuteNativeProfileSelection4011(RetainedCharacterRuleSourceInputs retained,
            XElement profile, CharacterCreationPrerequisiteAuthority authority,
            CharacterCreationRuleSourceScopeInvocation invocation)
        {
            // This executes only the shipped Priority selector. It grants no
            // amendment/source completion: the selected lifestyle amendment still
            // needs its own merger and consumer execution and closure receipts.
            if (_settingsProfileId != NativeSr5CreationProfiles.Priority
                || SettingsFile != NativeSr5CreationProfiles.SettingsFile
                || _buildMethod != CharacterCreationBuildMethods.Priority
                || _sourceInputs.StandaloneSettings5691 is not null
                || _sourceInputs.HasSourceDrift || _catalog.Overlays.Any(pack => pack.Enabled)
                || _customDirectories.Count != 1 || !MatchesRetainedSelection(retained)
                || CharacterCreationSkillsDigest.ComputeUtf8(retained.CharacterXml) != _rawCharacterXmlDigest
                || authority.SettingsProfileId != _settingsProfileId
                || authority.RawProfileInputsDigest != _rawProfileInputsDigest
                || profile.Name != "setting" || profile.HasAttributes
                || !ExactNativeSelectionLeaf4011(profile, "id", _settingsProfileId)
                || !ExactNativeSelectionLeaf4011(profile, "buildmethod", CharacterCreationBuildMethods.Priority)
                || profile.Elements().Where(node => node.Name.LocalName == "customdatadirectorynames")
                    .ToArray() is not [var selection]
                || !PlainNativeSelectionContainer4011(selection, "customdatadirectorynames")
                || selection.Elements().ToArray() is not [var entry]
                || !PlainNativeSelectionContainer4011(entry, "customdatadirectoryname")
                || !entry.Elements().Select(node => node.Name).SequenceEqual(
                    new XName[] { "directoryname", "enabled", "order" })
                || !ExactNativeSelectionLeaf4011(entry, "directoryname", NativeSr5CreationProfiles.PackageSelectionKey)
                || !ExactNativeSelectionLeaf4011(entry, "enabled", "True")
                || !ExactNativeSelectionLeaf4011(entry, "order", "0")
                || _character.Name != "character"
                || !ExactNativeSelectionLeaf4011(_character, "settings", _settingsProfileId)
                || !ExactNativeSelectionLeaf4011(_character, "buildmethod", CharacterCreationBuildMethods.Priority)
                || !ExactNativeSelectionLeaf4011(_character, "gameedition", "SR5")
                || !ExactNativeSelectionLeaf4011(_character, CharacterCreationLifestyleMechanicsRules.CapabilityElement,
                    CharacterCreationLifestyleMechanicsRules.Capability)
                || _character.Elements().Where(node => node.Name.LocalName == "customdatadirectorynames")
                    .ToArray() is not [var savedSelection]
                || !PlainNativeSelectionContainer4011(savedSelection, "customdatadirectorynames")
                || savedSelection.Elements().Count() != 1
                || !ExactNativeSelectionLeaf4011(savedSelection, "directoryname", _customDirectories[0].Name)) return null;

            string profileDigest = CharacterCreationFinalizationDigest.Compute(profile.ToString(SaveOptions.DisableFormatting));
            if (!invocation.HasCurrentProfileInvocation3212(_settingsProfileId, authority.RawProfileInputsDigest,
                    profileDigest, _rawCharacterXmlDigest)
                || !TryComputeEffectiveInputDigest(_catalog, SettingsFile, out string settingsDigest)
                || BindSelectedProfile(settingsDigest, _settingsProfileId) != authority.RawProfileInputsDigest
                || !TryResolveTarget(SettingsFile, ["settings"], "setting", _settingsProfileId, string.Empty, out var current)
                || current is null || !XNode.DeepEquals(profile, current)
                // Re-enter the actual ordered selector, including installed
                // manifests, GUID/version resolution and duplicate-path rejection.
                || !TryResolveProfileDirectories(profile, _catalog, out var resolved)
                || resolved.Length != 1
                || !retained.MatchesSelection(_settingsProfileId, resolved.Select(directory =>
                    new RetainedCharacterRuleSourceInputs.Selection(directory.Name, directory.Path,
                        directory.ManifestId?.ToString("D") ?? string.Empty, string.Join('.', directory.Version.Parts))))
                // The existing validator pins the exact two-file inventory AND
                // both byte hashes. A matching directory name cannot substitute.
                || !TryValidateNativeCreationPackage(_character, _settingsProfileId, profile, resolved)) return null;

            var selected = resolved[0];
            var settingsRead = _sourceInputs.DescribeCurrentCatalogFragment7644(Path.Combine(_catalog.BaseDataPath, SettingsFile));
            var files = new[] { "amend_lifestyles.xml", "manifest.xml" }.Select(file =>
            {
                var read = _sourceInputs.DescribeCurrentCatalogFragment7644(Path.Combine(selected.Path, file));
                return new { File = file, read.Identity, read.Digest };
            }).ToArray();
            if (_sourceInputs.HasSourceDrift
                || !invocation.HasCurrentProfileInvocation3212(_settingsProfileId, authority.RawProfileInputsDigest,
                    profileDigest, _rawCharacterXmlDigest)) return null;

            // Only hashes of private source paths leave this reader. The capture
            // binds discovery inventories as well as the selected source bytes.
            return new
            {
                Operation = "resolve-native-profile-directory-selection4011",
                invocation.CaptureDigest, RawPolicyDigest = retained.PolicyDigest,
                authority.SettingsProfileId, authority.RawProfileInputsDigest, ProfileDigest = profileDigest,
                OriginalCharacter = _rawCharacterXmlDigest,
                Selection = selection.ToString(SaveOptions.DisableFormatting),
                SavedSelection = savedSelection.ToString(SaveOptions.DisableFormatting),
                Settings = new { File = SettingsFile, settingsRead.Identity, settingsRead.Digest },
                Selected = new
                {
                    DocumentIndex = 0, Order = 0, Enabled = true,
                    Key = NativeSr5CreationProfiles.PackageSelectionKey,
                    selected.Name, ManifestId = selected.ManifestId?.ToString("D"),
                    Version = string.Join('.', selected.Version.Parts), Files = files
                }
            };
        }

        private static bool PlainNativeSelectionContainer4011(XElement node, XName name)
            => node.Name == name && !node.HasAttributes
                && node.Nodes().All(child => child is XElement
                    || child.GetType() == typeof(XText) && string.IsNullOrWhiteSpace(((XText)child).Value));

        private static bool ExactNativeSelectionLeaf4011(XElement parent, XName name, string expected)
            => parent.Elements().Where(node => node.Name.LocalName == name.LocalName).ToArray() is [var leaf]
                && leaf.Name == name && !leaf.HasAttributes && leaf.Nodes().ToArray() is [XText text]
                && text.GetType() == typeof(XText) && text.Value == expected;
    }
}
