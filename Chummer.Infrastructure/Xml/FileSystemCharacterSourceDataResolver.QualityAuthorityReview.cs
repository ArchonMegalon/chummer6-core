using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;

namespace Chummer.Infrastructure.Xml;

public sealed partial class FileSystemCharacterSourceDataResolver
{
    private sealed partial class SourceDataContext
    {
        public bool TryResolveCreationQualitiesPre1008Authority(
            CharacterCreationPrerequisiteDraft prerequisite,
            out CharacterCreationQualitiesAuthority authority)
        {
            using IDisposable sourceInputScope = _sourceInputs.Enter();
            authority = CharacterCreationQualitiesAuthority.Unavailable;
            if (_buildMethod is not (CharacterCreationBuildMethods.Priority or CharacterCreationBuildMethods.SumToTen))
                return false;
            // Reproduce the old compiler's anatomy from the same sources and an
            // exactly admitted prerequisite catalog. Keep every selected heritage,
            // talent, grant, empty-graph and source-drift check in the ordinary path.
            int? armCount = HasUnmodifiedCreationArms(prerequisite, allowHistoricalAuthority: true) ? 2 : null;
            // No prerequisite-aware requirement admission existed in this era.
            // Do not share the modern catalog cache or enable its new options.
            return TryResolveCreationQualitySources(out authority, armCount, pre1008: true);
        }

        private static bool HasPost1008QualityRecoveryEffects(XElement source)
            => source.Elements().Where(node => node.Name.LocalName is "bonus" or "firstlevelbonus")
                .SelectMany(node => node.Descendants())
                .Any(effect => effect.Name.LocalName is "physicalcmrecovery" or "stuncmrecovery" or "spelldicepool");
    }
}
