using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Infrastructure.Workspaces;

namespace Chummer.Tests;

public sealed partial class CharacterCareerInitiationTests
{
    [TestMethod]
    public void Selected_Art_from_a_disabled_book_does_not_authorize_its_metamagic()
    {
        using var f = new Fixture();
        f.SetBooks("SR5");
        string before = f.Saved().Document.Content;
        var quote = f.Read(BenefitSelection(Centering));
        Assert.IsFalse(quote.CanApply);
        CollectionAssert.Contains(quote.Blockers.ToArray(), "initiation_art_source_disabled");
        Assert.AreEqual(CharacterCareerInitiationOutcome.Conflict,
            f.Service.Commit(f.Owners.Capture(), new(Guid.NewGuid(), quote, Date)).Outcome);
        Assert.AreEqual(before, f.Saved().Document.Content);
    }

    [TestMethod]
    public void Quickening_source_grants_only_its_supported_capability_flag()
    {
        using var f = new Fixture();
        var quickening = new Guid("4ea558ed-0fe8-4b9e-b2fa-afffb3eb2476");
        var quickeningArt = new Guid("022c5efc-cd66-4e6e-8031-800a614d1cd8");
        var quote = f.Read(new(quickening, AcceptObligations: true) { ArtSourceId = quickeningArt });
        Assert.IsTrue(quote.CanApply, string.Join(";", quote.Blockers));
        Assert.AreEqual(13, quote.KarmaCost);
        var plan = new CharacterCareerInitiationPlan(Guid.NewGuid(), quote, Date);
        Assert.AreEqual(CharacterCareerInitiationOutcome.Applied,
            f.Service.Commit(f.Owners.Capture(), plan).Outcome);
        var saved = f.Xml();
        var benefit = saved.Element("metamagics")!.Elements("metamagic").Single();
        var flag = saved.Element("improvements")!.Elements("improvement").Single(x =>
            x.Element("improvementttype")!.Value == "QuickeningMetamagic");
        Assert.AreEqual(quickening.ToString("D"), benefit.Element("sourceid")!.Value);
        Assert.AreEqual(benefit.Element("guid")!.Value, flag.Element("sourcename")!.Value);
        Assert.AreEqual("Metamagic", flag.Element("improvementsource")!.Value);
        Assert.AreEqual("87", saved.Element("karma")!.Value);
        Assert.HasCount(1, saved.Element("expenses")!.Elements().ToArray());
        Assert.IsNull(saved.Element("sustainedspells"));
        Assert.AreEqual(CharacterCareerInitiationOutcome.Replayed,
            new OwnerBoundCharacterCareerInitiationService(new FileWorkspaceStore(f.StorePath), f.Owners, f.Authority)
                .Commit(f.Owners.Capture(), plan).Outcome);
    }

    [TestMethod]
    public void Fresh_Arts_require_explicit_source_choices_and_reopen_with_their_acquisition_grades()
    {
        using var f = new Fixture();
        Assert.IsFalse(f.Xml().Element("arts")!.HasElements);
        string before = f.Saved().Document.Content;
        var missing = f.Read(new(Centering, AcceptObligations: true));
        Assert.IsFalse(missing.CanApply);
        CollectionAssert.Contains(missing.Blockers.ToArray(), "initiation_prerequisite_not_met");
        Assert.AreEqual(CharacterCareerInitiationOutcome.Conflict,
            f.Service.Commit(f.Owners.Capture(), new(Guid.NewGuid(), missing, Date)).Outcome);
        Assert.AreEqual(before, f.Saved().Document.Content);

        var first = f.Plan(Centering);
        Assert.AreEqual(CenteringArt, first.Quote.Selection.ArtSourceId);
        var centering = first.Quote.Arts!.Single(a => a.SourceId == CenteringArt);
        Assert.IsNull(centering.ExistingInstanceXml);
        Assert.IsEmpty(centering.Blockers);
        Assert.AreEqual(CharacterCareerInitiationOutcome.Applied,
            f.Service.Commit(f.Owners.Capture(), first).Outcome);
        var savedArt = f.Xml().Element("arts")!.Elements("art").Single();
        AssertArt(savedArt, centering, 1);

        var reopened = new OwnerBoundCharacterCareerInitiationService(
            new FileWorkspaceStore(f.StorePath), f.Owners, f.Authority);
        var secondQuote = reopened.Read(f.Owners.Capture(), f.Id, BenefitSelection(Masking));
        Assert.IsNotNull(secondQuote);
        Assert.IsTrue(secondQuote.CanApply, string.Join(";", secondQuote.Blockers));
        Assert.AreEqual(2, secondQuote.NextGrade);
        Assert.IsNotNull(secondQuote.Arts!.Single(a => a.SourceId == CenteringArt).ExistingInstanceXml);
        var masking = secondQuote.Arts.Single(a => a.SourceId == MaskingArt);
        Assert.IsNull(masking.ExistingInstanceXml);
        var second = new CharacterCareerInitiationPlan(Guid.NewGuid(), secondQuote, Date);
        Assert.AreEqual(CharacterCareerInitiationOutcome.Applied,
            reopened.Commit(f.Owners.Capture(), second).Outcome);
        Assert.AreEqual(CharacterCareerInitiationOutcome.Replayed,
            reopened.Commit(f.Owners.Capture(), second).Outcome);

        var arts = f.Xml().Element("arts")!.Elements("art").ToArray();
        Assert.HasCount(2, arts);
        Assert.IsTrue(XNode.DeepEquals(savedArt,
            arts.Single(a => a.Element("sourceid")!.Value == CenteringArt.ToString("D"))));
        AssertArt(arts.Single(a => a.Element("sourceid")!.Value == MaskingArt.ToString("D")), masking, 2);
        Assert.HasCount(2, arts.Select(a => a.Element("guid")!.Value).Distinct().ToArray());

        static void AssertArt(XElement saved, CharacterCareerInitiationArt source, int grade)
        {
            Assert.AreNotEqual(Guid.Empty, Guid.Parse(saved.Element("guid")!.Value));
            Assert.AreEqual(source.SourceId.ToString("D"), saved.Element("sourceid")!.Value);
            Assert.AreEqual(source.Name, saved.Element("name")!.Value);
            Assert.AreEqual(source.Book, saved.Element("source")!.Value);
            Assert.AreEqual(source.Page, saved.Element("page")!.Value);
            Assert.AreEqual(grade.ToString(), saved.Element("grade")!.Value);
        }
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Name_only_Art_history_is_not_admitted_even_with_a_legal_source_selection(bool importedGrade)
    {
        using var f = new Fixture();
        if (importedGrade) ImportNativeGradeOne(f);
        f.Edit(root => root.Element("arts")!.Add(new XElement("art", new XElement("name", "Centering"))));
        string before = f.Saved().Document.Content;
        Assert.IsNull(f.Service.Read(f.Owners.Capture(), f.Id, BenefitSelection(Centering)));
        Assert.AreEqual(before, f.Saved().Document.Content);
    }
}
