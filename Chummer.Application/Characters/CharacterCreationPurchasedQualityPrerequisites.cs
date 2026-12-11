using System.Xml;
using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

internal static class CharacterCreationPurchasedQualityPrerequisites
{
    // A Finish catalogue can extend a validated historical state without
    // migrating its draft, price, source rows, grants or receipt ledger.
    internal static CharacterCreationQualitiesAuthority Extend(CharacterCreationQualitiesAuthority original,
        CharacterCreationPrerequisiteDraft prerequisite, CharacterCreationQualitiesBinding binding)
    {
        var facts = new List<CharacterCreationOwnedQualityPrerequisite>();
        foreach (var reference in prerequisite.TalentSelection?.GrantedQualities ?? [])
        {
            var grants = original.GrantedQualities.Where(grant =>
                CharacterCreationOwnedQualityPrerequisites.Matches(reference, grant.SourceId.ToString("D"), grant.Name)
                && grant.GrantDigest == CharacterCreationQualitiesRules.ComputeGrantDigest(grant)).ToArray();
            if (grants.Length != 1) continue;
            var grant = grants[0];
            var sources = original.Options.Where(option => option.SourceId == grant.SourceId && option.Name == grant.Name)
                .Select(option => option.SourceNodeXml).Distinct(StringComparer.Ordinal).ToArray();
            if (sources.Length != 1) continue;
            string xml;
            try { xml = XElement.Parse(sources[0]).ToString(SaveOptions.DisableFormatting); }
            catch (XmlException) { continue; }
            var fact = new CharacterCreationOwnedQualityPrerequisite("quality", grant.SourceId.ToString("D"), grant.Name,
                xml, CharacterCreationQualitiesRules.ComputeSourceNodeDigest(xml), original.SourceDigest,
                binding.RawCharacterXmlDigest, prerequisite.DraftDigest);
            if (CharacterCreationOwnedQualityPrerequisites.IsValid(fact)) facts.Add(fact);
        }
        var authority = original with { Options = original.Options.Select(option =>
        {
            if (option.IsSelectable || option.DisableReasonKey != CharacterCreationOwnedQualityPrerequisites.Unresolved
                || !CharacterCreationLegacySourceProjector.IsQualitySourceProjectable(option.SourceNodeXml,
                    option.ResolvedArmCount, option.SourceExecutionSchema)) return option;
            var source = XElement.Parse(option.SourceNodeXml);
            if (source.Descendants().Any(node => node.Name.LocalName.StartsWith("select", StringComparison.OrdinalIgnoreCase))) return option;
            var fact = facts.FirstOrDefault(value => CharacterCreationOwnedQualityPrerequisites.IsSatisfied(option.SourceNodeXml, value));
            if (fact is null) return option;
            var enabled = option with { IsSelectable = true, EligibilityIsExact = true, DisableReasonKey = null, OwnedPrerequisite = fact };
            return enabled with { OptionDigest = CharacterCreationQualitiesRules.ComputeOptionDigest(enabled) };
        }).ToArray() };
        return authority with { AuthorityDigest = CharacterCreationQualitiesRules.ComputeAuthorityDigest(authority) };
    }
}
