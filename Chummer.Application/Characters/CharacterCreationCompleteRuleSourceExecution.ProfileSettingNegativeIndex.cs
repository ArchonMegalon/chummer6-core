using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterCreationCompleteRuleSourceExecution
{
    internal enum ProfileSettingCandidateKind { Metadata, EssenceFormat, EssenceControl }

    // This is only a negative prefilter. A possible match takes the unchanged
    // cold predicate, including parsing, current domain/source admission, fresh
    // inventory capture, digests and uniqueness. No successful outcome is stored.
    internal sealed class ProfileSettingNegativeIndex
    {
        private readonly Dictionary<string, CandidateDigests> entries = new(StringComparer.Ordinal);
        private int retainedCharacters;

        internal bool MayMatch(CharacterCreationMysticAdeptPowerPointPolicy? source,
            string? digest, ProfileSettingCandidateKind kind)
        {
            // Oversized/absent inputs and a full index use the original path.
            if (source is null || string.IsNullOrWhiteSpace(source.CanonicalSourceXml)
                || source.CanonicalSourceXml.Length > 262144) return true;
            string xml = source.CanonicalSourceXml;
            if (!entries.TryGetValue(xml, out var candidates))
            {
                if (entries.Count >= 4 || retainedCharacters + xml.Length > 524288) return true;
                candidates = ReadCandidates(source);
                entries.Add(xml, candidates);
                retainedCharacters += xml.Length;
            }
            return kind switch
            {
                ProfileSettingCandidateKind.Metadata => digest is not null && candidates.Metadata.Contains(digest, StringComparer.Ordinal),
                ProfileSettingCandidateKind.EssenceFormat => candidates.EssenceFormat is { } format && format == digest,
                ProfileSettingCandidateKind.EssenceControl => digest is not null && candidates.EssenceControls.Contains(digest, StringComparer.Ordinal),
                _ => true
            };
        }

        internal void Clear()
        {
            entries.Clear();
            retainedCharacters = 0;
        }

        private sealed record CandidateDigests(string[] Metadata, string? EssenceFormat, string[] EssenceControls);

        private static CandidateDigests ReadCandidates(CharacterCreationMysticAdeptPowerPointPolicy source)
        {
            // Use the same bounded, DTD-free parser and exception behavior as
            // the cold predicates. A malformed source has no candidate digests.
            if (!TryReadProfileSettingCandidate3320(source, out var profile)) return new([], null, []);
            var metadata = new List<string>(3);
            string? essenceFormat = null;
            foreach (string field in new[] { "gameplayoptionname", "nuyenformat", "essenceformat" })
            {
                var leaves = profile!.Elements().Where(row => row.Name.LocalName == field).ToArray();
                if (leaves is not [var leaf] || leaf.Name != field || leaf.HasAttributes
                    || leaf.Nodes().ToArray() is not [XText text] || text.GetType() != typeof(XText)) continue;
                string digest = CharacterCreationFinalizationDigest.Compute(leaf.ToString(SaveOptions.DisableFormatting));
                // Metadata excludes whitespace, but Essence format deliberately
                // has no such test. Keep these candidate families independent.
                if (!string.IsNullOrWhiteSpace(text.Value)) metadata.Add(digest);
                if (field == "essenceformat") essenceFormat = digest;
            }
            // The typed reader rejects the entire control set on any malformed
            // control, including namespace shadows and duplicate occurrences.
            string[] controls = CharacterCreationEssenceSettingDefinitions.TryRead(profile!, out var typed)
                ? typed!.Settings.GroupBy(row => row.SourceValueDigest, StringComparer.Ordinal)
                    .Where(rows => rows.Count() == 1).Select(rows => rows.Key).ToArray()
                : [];
            return new(metadata.ToArray(), essenceFormat, controls);
        }
    }
}
