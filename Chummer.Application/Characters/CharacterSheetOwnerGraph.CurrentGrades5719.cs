using System.Xml.Linq;
using Chummer.Contracts.Characters;

namespace Chummer.Application.Characters;

internal sealed partial class CharacterSheetOwnerGraph
{
    internal CharacterCareerInitiationProjection.CurrentGrades5719? RetainedGrades5719 { get; private set; }

    private void ReadImportedGrades5719(CharacterCreationPriorityGrantAuthority3563? priority, XElement settings)
    {
        // Ordinary Career can buy these techniques before retained-import proof
        // exists. A saved marker selects validation only: ReadCurrentGrades5719
        // below still authenticates the entire grade/source/effect history. This
        // does not reconstruct a Priority selection or waive any Art requirement.
        bool needsGradeProof = Node(root, "metamagics")?.Elements("metamagic")
            .Any(m => Node(m, "bonus")?.Elements().Any(e =>
                e.Name == "quickeningmetamagic" || e.Name == "drainvalue") == true) == true;
        bool nativeTechnomancer = priority is not null && Flag(root, "created", false)
            && Text(root, "buildmethod", "") == CharacterCreationBuildMethods.Priority
            && Flag(root, "resenabled", false);
        if (priority?.IsImported5693 != true && !nativeTechnomancer && !needsGradeProof && Node(root, "arts")?.HasElements != true) return;
        bool selected = Int(root, "initiategrade", 0) != 0 || Int(root, "submersiongrade", 0) != 0
            || Node(root, "arts")?.HasElements == true
            || Node(root, "initiationgrades")?.HasElements == true || Node(root, "metamagics")?.HasElements == true
            || (Node(root, "improvements")?.Elements() ?? []).Any(x => Text(x, "improvementsource", "") is "Initiation" or "Submersion");
        if (!selected) return;
        var proof = CharacterCareerInitiationProjection.ReadCurrentGrades5719(root, settings, context);
        RetainedGrades5719 = proof;
        string digest = CharacterCreationFinalizationDigest.Compute(proof);
        sourceEvidence.Add(digest);
        // The entire saved history, including metadata, stays in calculation evidence.
        sourceEvidence.Add(CharacterCreationFinalizationDigest.Compute(new XElement("grade-history",
            new XElement(Node(root, "initiationgrades")!), new XElement(Node(root, "metamagics") ?? new XElement("metamagics")),
            Node(root, "arts") is { HasElements: true } arts ? new XElement(arts) : null)
            .ToString(SaveOptions.DisableFormatting)));
        checks.Add(() => CharacterCreationFinalizationDigest.Compute(
            CharacterCareerInitiationProjection.ReadCurrentGrades5719(root, settings, context)) == digest);
        expected.AddRange(proof.Caps.Select(Parse));
        foreach (var row in proof.Arts ?? [])
        {
            var saved = Node(root, "arts")!.Elements().Single(x => Id(x, "guid") == row.Id);
            Need(instances.Add(row.Id) && owners.Count < 4096, "duplicate-owner-instance", "arts");
            owners.Add(new Owner("Art", row.Id, row.SourceId, saved, Parse(row.SourceXml),
                Int(saved, "grade", 0), "", true, "arts/" + row.Id.ToString("D")));
        }
        foreach (var row in proof.Owners)
        {
            var saved = Node(root, "metamagics")!.Elements().Single(x => Id(x, "guid") == row.Id);
            Need(instances.Add(row.Id) && owners.Count < 4096, "duplicate-owner-instance", "metamagics");
            owners.Add(new Owner(proof.Resonance ? "Echo" : "Metamagic", row.Id, row.SourceId,
                saved, Parse(row.SourceXml), proof.Grade, "", true, "metamagics/" + row.Id.ToString("D")));
        }
    }

    private bool CompileImportedGradeOwner5719(Owner owner)
    {
        if (owner.Kind == "Art" && RetainedGrades5719?.Arts?.Any(x => x.Id == owner.Id) == true)
            return true; // ReadArts authenticated a plain, effect-free source row and saved instance.
        if (owner.Kind is not ("Metamagic" or "Echo") || RetainedGrades5719 is null) return false;
        var proof = RetainedGrades5719.Owners.Single(x => x.Id == owner.Id);
        expected.AddRange(proof.Effects.Select(Parse));
        return true;
    }
}
