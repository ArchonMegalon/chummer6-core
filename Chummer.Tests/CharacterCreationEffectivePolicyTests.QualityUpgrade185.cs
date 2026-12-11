using System.Text.Json;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    public void QualityUpgrade185_original_authority_is_reproduced_without_upgrading_choices_or_modifying_history()
    {
        using var run = Import1025();
        var workspace = run.Read();
        string before = JsonSerializer.Serialize(workspace);
        var prerequisite = workspace.Document.AuxiliaryState.CharacterCreationPrerequisiteDraft!;
        var pending = workspace.Document.AuxiliaryState.CharacterCreationQualitiesDraft!;
        var context = run.Resolver.TryCreateContext(workspace.Document.Content)!;
        Assert.IsTrue(context.TryResolveCreationQualitiesAuthority(prerequisite, out var current));
        string modern = JsonSerializer.Serialize(current);
        Assert.IsTrue(CharacterCreationQualityAuthorityCompatibility.TryResolve(prerequisite, pending, context, out var historical));
        Assert.AreEqual(pending.AuthorityDigest, historical.AuthorityDigest);
        Assert.AreEqual(pending.RuntimeDigest, historical.RuntimeDigest);
        Assert.AreEqual(historical.AuthorityDigest, CharacterCreationQualitiesRules.ComputeAuthorityDigest(historical));
        foreach (string name in new[] { "Slow Healer", "Dependent (Demanding)" })
        {
            Assert.IsTrue(current.Options.Single(row => row.Name == name).IsSelectable, name);
            Assert.IsFalse(historical.Options.Single(row => row.Name == name).IsSelectable, name);
        }
        Assert.AreEqual(2, historical.Options.Single(row => row.Name == "Ambidextrous").ResolvedArmCount);
        Assert.IsTrue(context.TryResolveCreationQualitiesAuthority(prerequisite, out var after));
        Assert.AreEqual(modern, JsonSerializer.Serialize(after), "A historical read must not poison the current catalog cache.");
        Assert.AreEqual(before, JsonSerializer.Serialize(run.Read()));
    }

    [TestMethod]
    [DataRow("quality-authority")]
    [DataRow("prerequisite-authority")]
    [DataRow("heritage-owner")]
    public void QualityUpgrade185_resealed_authority_or_selected_owner_cannot_claim_old_catalog(string mutation)
    {
        using var run = Import1025();
        var workspace = run.Read();
        var prerequisite = workspace.Document.AuxiliaryState.CharacterCreationPrerequisiteDraft!;
        var pending = workspace.Document.AuxiliaryState.CharacterCreationQualitiesDraft!;
        if (mutation == "quality-authority")
            pending = pending with { AuthorityDigest = CharacterCreationFinalizationDigest.ComputeUtf8("tampered") };
        else if (mutation == "prerequisite-authority")
            prerequisite = prerequisite with { AuthorityDigest = CharacterCreationFinalizationDigest.ComputeUtf8("tampered") };
        else
            prerequisite = prerequisite with { HeritageSelection = prerequisite.HeritageSelection! with
                { MetatypeSourceId = Guid.NewGuid().ToString("D") } };
        prerequisite = prerequisite with { DraftDigest = CharacterCreationPrerequisiteDraftIntegrity.ComputeDigest(prerequisite) };
        pending = pending with { DraftDigest = CharacterCreationFoundationDraftLedgerIntegrity.ComputeCanonicalDigest(
            pending with { DraftDigest = string.Empty }) };
        var context = run.Resolver.TryCreateContext(workspace.Document.Content)!;
        Assert.IsFalse(CharacterCreationQualityAuthorityCompatibility.TryResolve(prerequisite, pending, context, out _));
    }

    [TestMethod]
    public void QualityUpgrade185_same_context_and_fresh_reader_reject_changed_source_bytes()
    {
        using var run = Import1025();
        var workspace = run.Read();
        var prerequisite = workspace.Document.AuxiliaryState.CharacterCreationPrerequisiteDraft!;
        var pending = workspace.Document.AuxiliaryState.CharacterCreationQualitiesDraft!;
        var context = run.Resolver.TryCreateContext(workspace.Document.Content)!;
        Assert.IsTrue(CharacterCreationQualityAuthorityCompatibility.TryResolve(prerequisite, pending, context, out _));
        File.AppendAllText(Path.Combine(run.Directory, "source", "data", "qualities.xml"), "\n<!-- changed source -->\n");
        Assert.IsFalse(CharacterCreationQualityAuthorityCompatibility.TryResolve(prerequisite, pending, context, out _));
        var fresh = Resolver1025(run.Directory).TryCreateContext(workspace.Document.Content)!;
        Assert.IsFalse(CharacterCreationQualityAuthorityCompatibility.TryResolve(prerequisite, pending, fresh, out _));
    }
}
