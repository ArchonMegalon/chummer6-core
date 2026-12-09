using System.Xml.Linq;
using Chummer.Application.Characters;

namespace Chummer.Infrastructure.Xml;

public sealed partial class FileSystemCharacterSourceDataResolver
{
    private sealed partial class SourceDataContext : ICharacterModularCyberwareSourceContext
    {
        public bool TryResolveModularCyberwareSource(Guid sourceId, out CharacterModularCyberwareSource? source)
        {
            using IDisposable scope = _sourceInputs.Enter();
            source = null;
            try
            {
                if (sourceId == Guid.Empty || _sourceInputs.HasSourceDrift
                    || !TryResolveCareerSettingsProfile(out _, out string profile)
                    || !TryResolveTarget("cyberware.xml", ["cyberwares"], "cyberware", sourceId.ToString("D"), "",
                        out XElement? definition, out bool ambiguous, inspectIdentity: true)
                    || definition is null || ambiguous || !IsEnabledSource(LimbScalar3921(definition, "source"))
                    || !TryComputeEffectiveInputDigest(_catalog, "cyberware.xml", out string digest)
                    || !TryComputeSelectedCustomDataInputsDigestFor(_customDirectories, "cyberware.xml", out string custom)
                    || _sourceInputs.HasSourceDrift) return false;
                source = new(definition.ToString(SaveOptions.DisableFormatting), profile + "\0" + digest + "\0" + custom);
                return true;
            }
            catch (Exception e) when (e is InvalidOperationException or InvalidDataException or FormatException or System.Xml.XmlException)
            { return false; }
        }
    }
}
