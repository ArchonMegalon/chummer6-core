using System.Xml.Linq;
using Chummer.Contracts.Characters;
using Chummer.Application.Characters;

namespace Chummer.Infrastructure.Xml;

public sealed partial class FileSystemCharacterSourceDataResolver
{
    private sealed partial class SourceDataContext
    {
        private CharacterCreationOwnedQualityPrerequisite[] ResolveOwnedQualityPrerequisites(
            CharacterCreationPrerequisiteDraft? prerequisite)
        {
            // The saved talent label is not authority. Bind the exact selected
            // priority child and its grant references to the captured catalogue.
            if (prerequisite?.TalentSelection is not { } selected
                || prerequisite.BaseRawCharacterXmlDigest != _rawCharacterXmlDigest
                || prerequisite.BuildMethod != _buildMethod || prerequisite.SettingsProfileId != _settingsProfileId
                || !CharacterCreationQualitiesRules.IsCanonicalDigest(prerequisite.DraftDigest)
                || prerequisite.DraftDigest != CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(prerequisite with { DraftDigest = string.Empty })
                || !TryResolveCreationPrerequisiteAuthority(out var current) || !current.IsAuthoritative
                || current.Blockers.Count != 0 || current.AuthorityDigest != prerequisite.AuthorityDigest
                || _sourceInputs.HasSourceDrift) return [];
            var talents = current.Options.Where(option => option.SourceId == selected.PrioritySourceId)
                .SelectMany(option => option.TalentOptions).Where(option => option.IsEnabled && option.Blockers.Count == 0
                    && option.SelectionId == selected.SelectionId && option.Value == selected.Value
                    && option.PriorityChildNodeDigest == selected.PriorityChildNodeDigest
                    && option.SpecialAttributePoints == selected.SpecialAttributePoints
                    && option.Magic == selected.Magic && option.Resonance == selected.Resonance && option.Depth == selected.Depth
                    && option.GrantedQualities.SequenceEqual(selected.GrantedQualities, StringComparer.Ordinal)).ToArray();
            if (talents.Length != 1) return [];
            var result = new List<CharacterCreationOwnedQualityPrerequisite>();
            AddSources("quality", "qualities.xml", "qualities", selected.GrantedQualities, false);
            // Only ordinary purchased qualities may supplement the selected
            // talent. Old Heritage/Metatype rows cannot restore a replaced draft.
            AddSources("quality", "qualities.xml", "qualities", [], true);
            AddSources("power", "powers.xml", "powers", [], true);
            return _sourceInputs.HasSourceDrift ? [] : result.Distinct().ToArray();

            void AddSources(string kind, string file, string container, IReadOnlyList<string> grants, bool saved)
            {
                var owned = saved ? _character.Elements(container).SelectMany(node => node.Elements(kind))
                    .Where(node => kind != "quality" || node.Element("qualitysource")?.Value == "Selected").ToArray() : [];
                if (grants.Count == 0 && owned.Length == 0) return;
                if (!TryComputeEffectiveInputDigest(_catalog, file, out string digest)
                    || !TryEnumerateTargets(file, [container], kind, out var rows)) return;
                foreach (var reference in grants.Select(value => (Reference: value, Saved: (XElement?)null))
                    .Concat(owned.Where(node => node.Elements("sourceid").Count() == 1 && node.Elements("name").Count() == 1)
                        .Select(node => (Reference: node.Element("sourceid")!.Value, Saved: (XElement?)node))))
                {
                    var matches = rows.Where(row => CharacterCreationOwnedQualityPrerequisites.Matches(reference.Reference,
                        ReadValue(row, "id"), ReadValue(row, "name"))).Take(2).ToArray();
                    if (matches.Length != 1) continue;
                    var row = matches[0];
                    if (!Guid.TryParseExact(ReadValue(row, "id"), "D", out var id) || id == Guid.Empty
                        || !_enabledSourcebooks.Contains(ReadValue(row, "source"))) continue;
                    if (reference.Saved is { } instance
                        && (instance.Element("name")!.Value != ReadValue(row, "name")
                            || instance.Element("sourceid")!.HasAttributes || instance.Element("sourceid")!.HasElements
                            || instance.Element("name")!.HasAttributes || instance.Element("name")!.HasElements
                            || kind == "power" && (instance.Elements("rating").Count() != 1
                                || instance.Element("rating")!.HasAttributes || instance.Element("rating")!.HasElements
                                || !int.TryParse(ReadValue(instance, "rating"), out int rating) || rating <= 0))) continue;
                    string xml = XElement.Parse(row.ToString(SaveOptions.DisableFormatting), LoadOptions.None)
                        .ToString(SaveOptions.DisableFormatting);
                    var fact = new CharacterCreationOwnedQualityPrerequisite(kind, id.ToString("D"), ReadValue(row, "name"),
                        xml, CharacterCreationQualitiesRules.ComputeSourceNodeDigest(xml), digest,
                        _rawCharacterXmlDigest, prerequisite.DraftDigest);
                    if (CharacterCreationOwnedQualityPrerequisites.IsValid(fact)) result.Add(fact);
                }
            }
        }
    }
}
