using System.Xml.Linq;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

public static partial class Sr6LifePathIntegrity
{
    public static bool IsProfileConfirmed(Sr6LifePathProfileConfirmRequest? request)
        => request is { ExplicitlyConfirmed: true, Profile: { } profile }
           && request.OperationId != Guid.Empty && Sr6CreationFoundationIntegrity.ValidBinding(request.Binding)
           && request.Binding.ContentRevision < long.MaxValue
           && profile.Concept is { Length: <= 16384 } && profile.Description is { Length: <= 16384 }
           && profile.Background is { Length: <= 16384 };

    public static string ProfileReceiptDigest(Sr6LifePathProfileReceipt receipt)
        => Digest(receipt with { ReceiptDigest = "" });

    // This is a deterministic transform, not write authority. The SR6 service
    // must admit the original saved draft before the atomic store invokes it.
    public static bool TryApplyProfile(string xml, CharacterCreationBootstrapBinding bootstrap,
        Sr6LifePathProfile profile, out string updatedXml, out CharacterCreationBootstrapBinding updatedBootstrap)
    {
        updatedXml = "";
        updatedBootstrap = null!;
        if (!CharacterCreationBootstrapStoreIntegrity.IsValidBinding(bootstrap.WorkspaceId, bootstrap)
            || bootstrap.RulesetId != "sr6" || bootstrap.BuildMethod != Sr6CharacterCreationBuildMethods.LifePath
            || bootstrap.RawCharacterXmlDigest != CharacterCreationFoundationDraftLedgerIntegrity.ComputeRawCharacterXmlDigest(xml))
            return false;
        try
        {
            var document = XDocument.Parse(xml, LoadOptions.PreserveWhitespace);
            var root = document.Root;
            if (root is null || root.Name != "character") return false;
            foreach (var (field, value) in new[] { ("concept", profile.Concept), ("description", profile.Description), ("background", profile.Background) })
            {
                var nodes = root.Elements(field).ToArray();
                if (nodes.Length > 1 || nodes.Any(n => n.HasAttributes || n.HasElements)) return false;
                root.SetElementValue(field, value);
            }
            updatedXml = document.ToString(SaveOptions.DisableFormatting);
            var unsigned = bootstrap with
            {
                RawCharacterXmlDigest = CharacterCreationFoundationDraftLedgerIntegrity.ComputeRawCharacterXmlDigest(updatedXml),
                BindingDigest = ""
            };
            updatedBootstrap = unsigned with { BindingDigest = CharacterCreationBootstrapBindingDigest.Compute(unsigned) };
            return true;
        }
        catch (Exception error) when (error is System.Xml.XmlException or ArgumentException or InvalidOperationException)
        { return false; }
    }

    private static bool ValidProfileReceipt(Sr6LifePathProfileReceipt receipt)
        => receipt.Schema == Sr6LifePathProfileReceipt.SchemaV1 && IsProfileConfirmed(receipt.Command)
           && receipt.PreviousCharacterXml is { Length: > 0 }
           && receipt.PreviousBootstrap is not null && receipt.Bootstrap is not null
           && receipt.ReceiptDigest == ProfileReceiptDigest(receipt)
           && TryApplyProfile(receipt.PreviousCharacterXml, receipt.PreviousBootstrap, receipt.Command.Profile, out _, out var expected)
           && Digest(expected) == Digest(receipt.Bootstrap);
}
