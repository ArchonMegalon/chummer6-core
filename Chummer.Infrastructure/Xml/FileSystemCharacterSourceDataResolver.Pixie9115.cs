using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;

namespace Chummer.Infrastructure.Xml;

public sealed partial class FileSystemCharacterSourceDataResolver
{
    private sealed partial class SourceDataContext
    {
        private CharacterCreationMetatypeCatalogAuthority ProjectLifeModulePixieCatalog9115(
            XDocument document, CharacterCreationMetatypeCatalogAuthority catalog)
        {
            if (!catalog.IsAuthoritative || _buildMethod != CharacterCreationBuildMethods.LifeModules)
                return catalog;
            var rows = document.Root?.Elements("metatypes").Elements("metatype").Where(candidate =>
                candidate.Element("id")?.Value == CharacterCreationLifeModulePixie9115.SourceId
                || candidate.Element("name")?.Value == "Pixie").ToArray();
            if (rows is not [var row] || !CharacterCreationMetatypeCatalogProjector.TryProjectPixie9115(
                row, catalog.SourceContext, _sourceInputs.CreationSourceExecutionSchema, out var option))
                return catalog;
            var failure = option with { IsEnabled = false,
                Blockers = option.Blockers.Concat(["life-module-pixie-source-closure-unavailable"]).Distinct(StringComparer.Ordinal).ToArray() };
            CharacterCreationMetatypeCatalogAuthority Result(CharacterCreationMetatypeOptionProjection value)
                => catalog with { Options = catalog.Options.Where(item => item.OptionId != value.OptionId).Append(value).ToArray() };
            if (!option.IsEnabled || !TryComputeEffectiveInputDigest(_catalog, "qualities.xml", out string qualityDigest)
                || !TryEnumerateTargets("qualities.xml", ["qualities"], "quality", out var qualities)
                || !TryComputeEffectiveInputDigest(_catalog, "critterpowers.xml", out string powerDigest)) return Result(failure);
            var blockers = new List<string>();
            var grants = CharacterCreationMagicResonanceAuthorityProjector.ResolveQualityReferences(
                option.GrantedQualities.Select(item => (Reference: item.Name, Selection: string.Empty)).ToArray(),
                qualities, [], qualityDigest, string.Empty, catalog.SourceContext.EnabledSourcebooks, blockers);
            var powers = new List<CharacterCreationMetatypeCritterPower9115>();
            foreach (var grant in row.Element("powers")!.Elements("power"))
            {
                // Name precedence is resolved before enabled-book admission. In particular,
                // disabled HS Vanishing must never fall through to the AET collision.
                if (!TryResolveSheetGrantSourceId9115("CritterPower", grant.Value, out var id, pixieDeclaration9115: true)
                    || !TryResolveSheetOwnerRow7573("CritterPower", id, out var power, out var name, out var book)
                    || power is null) return Result(failure);
                string xml = power.ToString(SaveOptions.DisableFormatting);
                powers.Add(new(name, grant.Attribute("select")!.Value, id.ToString("D"), book, xml,
                    CharacterCreationQualitiesRules.ComputeSourceNodeDigest(xml), powerDigest));
            }
            option = option with { CritterPowers9115 = powers.ToArray() };
            if (blockers.Count != 0 || !CharacterCreationLifeModuleRacialGrants8590.TryProject(option, grants,
                    catalog.SourceContext.AuthorityDigest, out _, out var effects)
                || !TryValidateLifeModuleRacialSkillTargets8590(effects)
                || !TryValidateNamedRacialSkills9115(effects)
                || !CharacterCreationLifeModulePixie9115.TryCompilePowers(option, catalog.SourceContext.AuthorityDigest, out _, out _)
                || _sourceInputs.HasSourceDrift) return Result(failure);
            return Result(option);
        }

        private bool TryValidateNamedRacialSkills9115(IReadOnlyList<XElement> effects)
        {
            foreach (var effect in effects.Where(candidate => candidate.Element("improvementttype")?.Value == "SpecialSkills"
                && candidate.Element("improvedname")?.Value == "Name"))
            {
                string name = effect.Element("target")?.Value ?? string.Empty;
                if (!TryResolveSheetNamedSourceId7573("Skill", name, out var id)
                    || !TryResolveActiveSkillSource(id.ToString("D"), out var skill)
                    || skill.Name != name || skill.IsExotic) return false;
            }
            return !_sourceInputs.HasSourceDrift;
        }
    }
}
