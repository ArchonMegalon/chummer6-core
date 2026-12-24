using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ReadyContext = Chummer.Tests.CharacterCreationFinalizationServiceTests.ReadyContext;
using C = Chummer.Contracts.Characters.CharacterCreationCompleteCoverage;
using D = Chummer.Contracts.Characters.CharacterCreationPolicyDomain;
using E = Chummer.Contracts.Characters.CharacterCreationCompleteEvaluability;
using K = Chummer.Contracts.Characters.CharacterCreationCompleteObligationKind;
using O = Chummer.Contracts.Characters.CharacterCreationConsumerPolicyOperation;
using R = Chummer.Contracts.Characters.CharacterCreationCompleteReason;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    private static CharacterCreationCompletionReviewRequest Request386(CharacterCreationCompletionReviewInputs inputs)
        => Request(inputs, CharacterCreationPolicyRequirement.None) with
        { CompleteAssessmentSchema = CharacterCreationCompleteAssessment.SchemaV4 };

    private static CharacterCreationCompleteObligation Domain386(CharacterCreationCompleteAssessment assessment, D domain)
        => assessment.Obligations.Single(row => row.Kind == K.PolicyDomain && row.Domain == domain);

    private static CharacterCreationMysticAdeptPowerPointPolicy CanonicalSettingsPolicy386()
    {
        Assert.IsTrue(CharacterCreationBootstrapProfiles.TryResolveCanonicalSettingsProfileId(
            CharacterCreationBuildMethods.Priority, out string profileId));
        byte[] bytes = File.ReadAllBytes(Path.Combine(ReadyContext.FindCoreRoot(), "Chummer", "data",
            CharacterCreationBootstrapProfiles.SettingsSourceFile(profileId)));
        using var stream = new MemoryStream(bytes);
        string xml = XDocument.Load(stream).Root!.Element("settings")!.Elements("setting")
            .Single(row => row.Element("id")!.Value == profileId).ToString(SaveOptions.DisableFormatting);
        string digest = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes));
        Assert.IsTrue(CharacterCreationMysticAdeptPowerPointRules.TryCreatePolicy(profileId, digest, xml, out var policy));
        return policy!;
    }

    private static void AssertCanonicalSettingsPolicy386(CharacterCreationMysticAdeptPowerPointPolicy? policy,
        bool expected)
    {
        Assert.AreEqual(expected, CharacterCreationMysticAdeptPowerPointRules.IsValidPolicy(policy));
        Assert.AreEqual(expected, CharacterCreationCompletionDraftTransaction.MatchesCanonicalSettingsPolicy(policy));
    }

    private static Dictionary<(string Profile, string Inputs, string Xml, CharacterRetainedSettingsFile? File),
        CharacterCreationMysticAdeptPowerPointPolicy> SettingsPolicyCache386(IDisposable operation)
        => (Dictionary<(string, string, string, CharacterRetainedSettingsFile?), CharacterCreationMysticAdeptPowerPointPolicy>)
            operation.GetType().GetField("SettingsPolicies", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(operation)!;

    private static int SettingsPolicyCharacters386(IDisposable operation)
        => (int)operation.GetType().GetField("SettingsPolicyCharacters", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(operation)!;

    [TestMethod]
    public void Complete386_Canonical_settings_policy_shares_reconstruction_rechecks_changes_and_disposes_scope()
    {
        var source = CanonicalSettingsPolicy386();
        AssertCanonicalSettingsPolicy386(null, false);
        AssertCanonicalSettingsPolicy386(source, true); // Cold, outside an operation.
        var xml = XElement.Parse(source.CanonicalSourceXml, LoadOptions.PreserveWhitespace);
        xml.Element("karmacost")!.SetElementValue("karmamysadpp", source.KarmaPerPowerPoint + 1);
        string changedXml = xml.ToString(SaveOptions.DisableFormatting);
        Assert.IsTrue(CharacterCreationMysticAdeptPowerPointRules.TryCreatePolicy(source.SettingsProfileId,
            source.SettingsInputsDigest, changedXml, out var changed));
        var operation = CharacterCreationCompletionDraftTransaction.BeginValidationOperation();
        var cache = SettingsPolicyCache386(operation);
        CharacterCreationMysticAdeptPowerPointPolicy reconstructed;
        using (operation)
        {
            Assert.AreEqual(0, cache.Count);
            Assert.AreEqual(0, SettingsPolicyCharacters386(operation));
            Assert.IsTrue(CharacterCreationCompletionDraftTransaction.MatchesSettingsPolicy(source));
            reconstructed = cache.Values.Single();
            Assert.AreNotSame(source, reconstructed);
            Assert.AreNotSame(source.SourceAnchorIds, reconstructed.SourceAnchorIds);
            AssertCanonicalSettingsPolicy386(source, true);
            AssertCanonicalSettingsPolicy386(null, false);
            Assert.AreSame(reconstructed, cache.Values.Single());
            Assert.AreEqual(source.CanonicalSourceXml.Length, SettingsPolicyCharacters386(operation));

            // A new source key cannot lend its reconstructed price to stale caller fields.
            AssertCanonicalSettingsPolicy386(source with { CanonicalSourceXml = changedXml }, false);
            AssertCanonicalSettingsPolicy386(changed, true);
            Assert.IsTrue(CharacterCreationCompletionDraftTransaction.MatchesSettingsPolicy(changed));
            AssertCanonicalSettingsPolicy386(source, true);
            Assert.AreEqual(2, cache.Count);
            Assert.AreEqual(source.CanonicalSourceXml.Length + changedXml.Length, SettingsPolicyCharacters386(operation));
            Assert.AreSame(reconstructed, cache.Values.Single(row => row.CanonicalSourceXml == source.CanonicalSourceXml));
        }
        Assert.AreEqual(0, cache.Count);
        Assert.AreEqual(0, SettingsPolicyCharacters386(operation));
        Assert.IsNull(typeof(CharacterCreationCompletionDraftTransaction)
            .GetField("currentValidation", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null));
        AssertCanonicalSettingsPolicy386(source, true);
        Assert.AreEqual(0, cache.Count);
        using var next = CharacterCreationCompletionDraftTransaction.BeginValidationOperation();
        Assert.AreEqual(0, SettingsPolicyCache386(next).Count);
        Assert.AreEqual(0, SettingsPolicyCharacters386(next));
        AssertCanonicalSettingsPolicy386(source, true);
        Assert.AreNotSame(reconstructed, SettingsPolicyCache386(next).Values.Single());
    }

    [TestMethod]
    public void Complete386_Canonical_settings_policy_rejects_tampering_cold_and_warm_even_when_resealed()
    {
        var source = CanonicalSettingsPolicy386();
        string drift = CharacterCreationMagicResonanceDigest.ComputeUtf8("complete386-different-settings");
        CharacterCreationMysticAdeptPowerPointPolicy[] tampered =
        [
            source with { KarmaPerPowerPoint = source.KarmaPerPowerPoint + 1 },
            source with { PrioritySpellsAsPowerPoints = !source.PrioritySpellsAsPowerPoints },
            source with { UsesSeparateMagicAttribute = !source.UsesSeparateMagicAttribute },
            source with { CanonicalSourceXmlDigest = drift },
            source with { SourceAnchorIds = [] },
            source with { SourceAnchorIds = source.SourceAnchorIds.Reverse().ToArray() },
            source with { SourceAnchorIds = [.. source.SourceAnchorIds, "unverified"] },
            source with { SourceAnchorIds = null! }
        ];
        CharacterCreationMysticAdeptPowerPointPolicy[] invalid =
        [
            .. tampered,
            .. tampered.Select(policy => policy with
                { PolicyDigest = CharacterCreationMysticAdeptPowerPointRules.ComputePolicyDigest(policy) }),
            source with { PolicyDigest = drift },
            source with { PolicyDigest = string.Empty },
            source with { SettingsInputsDigest = drift },
            source with { SettingsInputsDigest = "invalid" },
            source with { SettingsProfileId = source.SettingsProfileId + "-other" },
            source with { CanonicalSourceXml = "<setting>" },
            source with { CanonicalSourceXml = source.CanonicalSourceXml + "\n" }
        ];
        foreach (var policy in invalid) AssertCanonicalSettingsPolicy386(policy, false);
        using var operation = CharacterCreationCompletionDraftTransaction.BeginValidationOperation();
        AssertCanonicalSettingsPolicy386(source, true);
        foreach (var policy in invalid)
        {
            AssertCanonicalSettingsPolicy386(policy, false);
            AssertCanonicalSettingsPolicy386(source, true);
        }

        // A genuine new input digest is valid once its entire policy is reconstructed.
        Assert.IsTrue(CharacterCreationMysticAdeptPowerPointRules.TryCreatePolicy(source.SettingsProfileId,
            drift, source.CanonicalSourceXml, out var changedInputs));
        AssertCanonicalSettingsPolicy386(changedInputs, true);
        var roundTrip = JsonSerializer.Deserialize<CharacterCreationMysticAdeptPowerPointPolicy>(JsonSerializer.Serialize(source));
        Assert.AreNotSame(source.SourceAnchorIds, roundTrip!.SourceAnchorIds);
        AssertCanonicalSettingsPolicy386(roundTrip, true);
    }

    [TestMethod]
    public void Complete386_Canonical_settings_policy_freshly_serializes_mutable_anchors_after_warm_lookup()
    {
        var source = CanonicalSettingsPolicy386();
        var anchors = source.SourceAnchorIds.ToList();
        var policy = source with { SourceAnchorIds = anchors };
        AssertCanonicalSettingsPolicy386(policy, true);
        using var operation = CharacterCreationCompletionDraftTransaction.BeginValidationOperation();
        AssertCanonicalSettingsPolicy386(policy, true);
        var reconstructed = SettingsPolicyCache386(operation).Values.Single();
        string originalAnchor = anchors[0];
        anchors[0] = originalAnchor + "-changed";
        AssertCanonicalSettingsPolicy386(policy, false);
        var resealed = policy with { PolicyDigest = CharacterCreationMysticAdeptPowerPointRules.ComputePolicyDigest(policy) };
        AssertCanonicalSettingsPolicy386(resealed, false);
        anchors[0] = originalAnchor;
        AssertCanonicalSettingsPolicy386(policy, true);
        AssertCanonicalSettingsPolicy386(resealed, false);
        anchors.Reverse();
        AssertCanonicalSettingsPolicy386(policy, false);
        anchors.Reverse();
        anchors.Add(originalAnchor);
        AssertCanonicalSettingsPolicy386(policy, false);
        anchors.RemoveAt(anchors.Count - 1);
        AssertCanonicalSettingsPolicy386(policy, true);
        Assert.AreSame(reconstructed, SettingsPolicyCache386(operation).Values.Single());
        CollectionAssert.AreEqual(source.SourceAnchorIds.ToArray(), reconstructed.SourceAnchorIds.ToArray());
        Assert.AreEqual(source.CanonicalSourceXml.Length, SettingsPolicyCharacters386(operation));
    }

    [TestMethod]
    public void Complete386_Canonical_settings_policy_binds_retained_file_identity_and_refuses_xml_mismatch()
    {
        var source = CanonicalSettingsPolicy386();
        // Derive a standalone file from the shipped profile, preserving its rules.
        var settings = XElement.Parse(source.CanonicalSourceXml, LoadOptions.PreserveWhitespace);
        settings.Name = "settings";
        settings.SetElementValue("id", Guid.Empty.ToString("D"));
        string directory = Path.Combine(Path.GetTempPath(), "chummer-complete386-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string path = Path.Combine(directory, "complete386.xml");
            settings.Save(path, SaveOptions.DisableFormatting);
            byte[] bytes = File.ReadAllBytes(path);
            using var stream = new MemoryStream(bytes);
            var canonical = XElement.Load(stream, LoadOptions.PreserveWhitespace);
            canonical.Name = "setting";
            var file = new CharacterRetainedSettingsFile(CharacterRetainedSettingsFile.LegacyNamespace,
                Path.GetFileName(path), "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes)),
                canonical.Element("id")!.Value, canonical.Element("name")!.Value);
            Assert.IsTrue(file.IsSelectedBy(file.FileName));
            Assert.IsTrue(CharacterCreationMysticAdeptPowerPointRules.TryCreatePolicy(file.FileName, file.SourceSha256,
                canonical.ToString(SaveOptions.DisableFormatting), file, out var retained));
            AssertCanonicalSettingsPolicy386(retained, true);
            var wrongName = new XElement(canonical);
            wrongName.SetElementValue("name", file.AuthorProvidedName + "-other");
            CharacterRetainedSettingsFile[] invalidFiles =
            [
                file with { Namespace = "other/settings" }, file with { FileName = "other.xml" },
                file with { SourceSha256 = "invalid" }, file with { AuthorProvidedId = source.SettingsProfileId },
                file with { AuthorProvidedName = file.AuthorProvidedName + "-other" }
            ];
            CharacterCreationMysticAdeptPowerPointPolicy[] invalid =
            [
                .. invalidFiles.Select(value => retained! with { RetainedSettingsFile = value }),
                retained! with { RetainedSettingsFile = null },
                retained! with { CanonicalSourceXml = wrongName.ToString(SaveOptions.DisableFormatting) },
                retained! with { CanonicalSourceXml = source.CanonicalSourceXml }
            ];
            foreach (var policy in invalid) AssertCanonicalSettingsPolicy386(policy, false);
            using var operation = CharacterCreationCompletionDraftTransaction.BeginValidationOperation();
            AssertCanonicalSettingsPolicy386(retained, true);
            var cache = SettingsPolicyCache386(operation);
            var reconstructed = cache.Values.Single();
            AssertCanonicalSettingsPolicy386(retained! with { RetainedSettingsFile = file with { } }, true);
            Assert.AreSame(reconstructed, cache.Values.Single());
            foreach (var policy in invalid)
            {
                AssertCanonicalSettingsPolicy386(policy, false);
                AssertCanonicalSettingsPolicy386(policy with
                    { PolicyDigest = CharacterCreationMysticAdeptPowerPointRules.ComputePolicyDigest(policy) }, false);
            }
            // A different well-formed file identity changes the policy digest and cache key.
            var changedFile = file with { SourceSha256 = source.SettingsInputsDigest };
            Assert.AreNotEqual(file.SourceSha256, changedFile.SourceSha256);
            AssertCanonicalSettingsPolicy386(retained! with { RetainedSettingsFile = changedFile }, false);
            Assert.IsTrue(CharacterCreationMysticAdeptPowerPointRules.TryCreatePolicy(file.FileName, file.SourceSha256,
                retained!.CanonicalSourceXml, changedFile, out var changed));
            AssertCanonicalSettingsPolicy386(changed, true);
            AssertCanonicalSettingsPolicy386(retained, true);
            Assert.AreEqual(2, cache.Count);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [TestMethod]
    public void Complete386_Canonical_settings_policy_remains_valid_when_operation_cache_is_full()
    {
        var source = CanonicalSettingsPolicy386();
        using var operation = CharacterCreationCompletionDraftTransaction.BeginValidationOperation();
        int retainedCharacters = 0;
        for (int i = 0; i < 6; i++)
        {
            var xml = XElement.Parse(source.CanonicalSourceXml, LoadOptions.PreserveWhitespace);
            xml.SetElementValue("name", "Complete386 " + i);
            string canonicalXml = xml.ToString(SaveOptions.DisableFormatting);
            Assert.IsTrue(CharacterCreationMysticAdeptPowerPointRules.TryCreatePolicy(source.SettingsProfileId,
                source.SettingsInputsDigest, canonicalXml, out var policy));
            AssertCanonicalSettingsPolicy386(policy, true);
            AssertCanonicalSettingsPolicy386(policy! with { KarmaPerPowerPoint = policy.KarmaPerPowerPoint + 1 }, false);
            AssertCanonicalSettingsPolicy386(policy, true);
            if (i < 4) retainedCharacters += canonicalXml.Length;
            Assert.AreEqual(Math.Min(i + 1, 4), SettingsPolicyCache386(operation).Count);
            Assert.AreEqual(retainedCharacters, SettingsPolicyCharacters386(operation));
        }
    }

    [TestMethod]
    [DataRow("core", CharacterCreationBuildMethods.Priority)]
    [DataRow("selected", CharacterCreationBuildMethods.Priority)]
    [DataRow("all", CharacterCreationBuildMethods.Priority)]
    [DataRow("selected", CharacterCreationBuildMethods.SumToTen)]
    public void Complete386_Real_book_selection_admission_and_independent_cold_replay(string selection, string method)
    {
        string[] expectedBooks = [];
        using var context = ReadyContext.Create(false, buildMethod: method,
            amendSettings: settings => settings.SetElementValue("allowfreegrids", false),
            prepareSource: root =>
            {
                // All means the real fixture's entire book catalog, never an
                // invented wildcard or an empty-list-means-all convention.
                expectedBooks = (selection == "all"
                    ? XDocument.Load(Path.Combine(root, "data", "books.xml")).Root!.Element("books")!
                        .Elements("book").Select(book => book.Element("code")!.Value.Trim())
                    : selection == "selected" ? new[] { "SR5", "HT" } : new[] { "SR5" })
                    .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToArray();
                Assert.IsTrue(CharacterCreationBootstrapProfiles.TryResolveCanonicalSettingsProfileId(method, out string id));
                string path = Path.Combine(root, "data", CharacterCreationBootstrapProfiles.SettingsSourceFile(id));
                var document = XDocument.Load(path);
                var profile = document.Root!.Element("settings")!.Elements("setting")
                    .Single(row => row.Element("id")!.Value == id);
                profile.Elements("books").Remove();
                profile.Add(new XElement("books", expectedBooks.Reverse().Select(book => new XElement("book", book))));
                document.Save(path);
            });
        var inputs = LoadConsumption(context);
        CollectionAssert.AreEqual(expectedBooks, inputs.EffectivePolicy!.EnabledSourcebooks.ToArray());
        Assert.AreEqual(selection != "core", inputs.Lifestyles.Authority.FreeGridsEnabled);
        var original = context.Store.Get(context.WorkspaceId).Value!;
        var sourceContext = context.Resolver.TryCreateContext(original.Document.Content)!;
        Assert.IsTrue(sourceContext.TryIsBookEnabled("SR5", out bool coreEnabled));
        Assert.IsTrue(coreEnabled);
        Assert.IsTrue(sourceContext.TryIsBookEnabled("HT", out bool htEnabled));
        Assert.AreEqual(selection != "core", htEnabled);

        var request = Request386(inputs);
        var authority = CharacterCreationCompleteAssessmentService.FromFullAuthority(inputs, request);
        var fullExecution = CharacterCreationCompleteProfileExecution.FromFull(inputs, request, authority);
        Assert.IsNotNull(fullExecution);
        foreach (var domain in new[] { D.Profile, D.Books })
        {
            Assert.AreEqual(E.CandidateDependent, Domain386(authority, domain).Evaluability);
            Assert.AreEqual(C.Pending, Domain386(authority, domain).Coverage);
            Assert.IsTrue(fullExecution.EvaluationsFor(authority).ContainsKey("domain:" + domain));
        }
        var full = CharacterCreationCompletionReviewService.Review(inputs, request);
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, full.Outcome, string.Join(",", full.Blockers));
        foreach (var domain in new[] { D.Profile, D.Books })
            Assert.AreEqual(C.Evaluated, Domain386(full.Value!.CompleteAssessment!, domain).Coverage);
        Assert.IsTrue(full.Value!.CompleteAssessment!.Obligations.Where(row => row.Kind is K.Source or K.Sourcebook)
            .All(row => row.Coverage == C.Unresolved));
        Assert.IsTrue(full.Value.CompleteAssessment.Obligations.Where(row => row.Kind == K.ActiveGraph
            && row.Operation is O.Amendments or O.Errata or O.Campaign or O.CharacterMechanics)
            .All(row => row.Coverage == C.Unresolved));
        Assert.AreEqual(C.Unresolved, Domain386(full.Value.CompleteAssessment, D.OtherSettings).Coverage);
        Assert.IsFalse(full.Value.CompleteAssessment.SatisfiesComplete);

        Assert.IsTrue(CharacterCreationCompletionBootstrapSnapshot.TryCapture(sourceContext, original.Document.Content, out var bootstrap));
        var captured = CharacterCreationSelectedCompletionEvaluator.Capture(original, bootstrap, inputs, request);
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, captured.Outcome, string.Join(",", captured.Blockers));
        Assert.IsTrue(CharacterCreationCompletionReplayCodec.TryEncode(bootstrap, captured.Value!, out var archive));
        Assert.IsTrue(CharacterCreationCompletionReplayCodec.TryDecode(archive, out var coldBootstrap, out var cold));
        var replay = CharacterCreationSelectedCompletionEvaluator.Replay(original, coldBootstrap, cold, request);
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, replay.Outcome, string.Join(",", replay.Blockers));
        Assert.AreEqual(JsonSerializer.Serialize(full.Value.CompleteAssessment), JsonSerializer.Serialize(replay.Value!.CompleteAssessment));

        var originalSelections = CharacterCreationCompletionPreservationRules.SnapshotOriginal(inputs);
        var selectedAuthority = CharacterCreationCompleteAssessmentService.FromSelectedAuthority(cold!, request,
            originalSelections, inputs.Contacts.OriginalEffects);
        var selectedExecution = CharacterCreationCompleteProfileExecution.FromSelected(cold!, request,
            originalSelections, inputs.Contacts.OriginalEffects, selectedAuthority);
        Assert.IsNotNull(selectedExecution);
        CollectionAssert.AreEquivalent(fullExecution.EvaluationsFor(authority).ToArray(),
            selectedExecution.EvaluationsFor(selectedAuthority).ToArray());

        var blocked = CharacterCreationCompleteAssessmentService.AssessAuthority(inputs,
            request with { PolicyRequirement = CharacterCreationPolicyRequirement.Complete });
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Blocked, blocked.Outcome);
        Assert.IsFalse(blocked.Value!.MayRequestCompleteCandidate);
    }

    [TestMethod]
    public void Complete386_Missing_malformed_duplicate_and_mismatched_canonical_authority_stays_unresolved()
    {
        using var context = Context332();
        var inputs = LoadConsumption(context);
        var policy = inputs.EffectivePolicy!;
        var source = inputs.Magic.Authority.MysticAdeptPowerPointPolicy!;
        Assert.IsTrue(CharacterCreationCompleteProfileExecution.SupportsDomain(policy, source, D.Profile));
        Assert.IsTrue(CharacterCreationCompleteProfileExecution.SupportsDomain(policy, source, D.Profile, out var validated));
        Assert.AreEqual(source.CanonicalSourceXml, validated!.ToString(SaveOptions.DisableFormatting));
        var forged = source with { SourceAnchorIds = [.. source.SourceAnchorIds, "unverified"] };
        Assert.IsFalse(CharacterCreationCompleteProfileExecution.SupportsDomain(policy, forged, D.Profile));
        Assert.IsFalse(CharacterCreationCompleteProfileExecution.SupportsDomain(policy, forged, D.Profile, out var refused));
        Assert.IsNull(refused);
        Assert.IsFalse(CharacterCreationCompleteProfileExecution.SupportsDomain(policy, null, D.Profile));
        Assert.IsFalse(CharacterCreationCompleteProfileExecution.SupportsDomain(policy,
            source with { CanonicalSourceXml = "<setting>" }, D.Profile));
        Assert.IsFalse(CharacterCreationCompleteProfileExecution.SupportsDomain(policy,
            source with { SettingsProfileId = Guid.NewGuid().ToString("D") }, D.Profile));
        Assert.IsFalse(CharacterCreationCompleteProfileExecution.SupportsDomain(policy,
            source with { SettingsInputsDigest = CharacterCreationFinalizationDigest.Compute("different-profile") }, D.Profile));
        Assert.IsFalse(CharacterCreationCompleteProfileExecution.SupportsDomain(policy with
            { Sources = [.. policy.Sources, policy.Sources.Single(row => row.SourceId == "profile")] }, source, D.Profile));

        foreach (string? booksXml in new[]
        {
            null, "<books><book>SR5</book></books><books><book>SR5</book></books>",
            "<books><book>SR5</book><book>sr5</book></books>", "<books><book /></books>",
            "<books><book><code>SR5</code></book></books>", "<books><book active=\"true\">SR5</book></books>",
            "<books selected=\"all\"><book>SR5</book></books>", "<books>SR5</books>",
            "<books><unknown>SR5</unknown></books>", "<books><book>SR5!</book></books>"
        })
        {
            var xml = XElement.Parse(source.CanonicalSourceXml, LoadOptions.PreserveWhitespace);
            xml.Elements("books").Remove();
            if (booksXml is not null) xml.Add(XElement.Parse("<root>" + booksXml + "</root>").Elements());
            Assert.IsTrue(CharacterCreationMysticAdeptPowerPointRules.TryCreatePolicy(source.SettingsProfileId,
                source.SettingsInputsDigest, xml.ToString(SaveOptions.DisableFormatting), out var changedSource));
            var changedPolicy = policy with
            {
                BooksInputsDigest = xml.Element("books") is { } books
                    ? CharacterCreationFinalizationDigest.Compute(books.ToString(SaveOptions.DisableFormatting)) : null
            };
            Assert.IsFalse(CharacterCreationCompleteProfileExecution.SupportsDomain(changedPolicy, changedSource, D.Books), booksXml);
        }
        // Canonical bytes, selected books and the books-node digest must all agree.
        foreach (var changed in new[]
        {
            policy with { EnabledSourcebooks = ["SR5", "HT"] },
            policy with { EnabledSourcebooks = ["SR5", "SR5"] },
            policy with { BooksInputsDigest = null },
            policy with { BooksInputsDigest = CharacterCreationFinalizationDigest.Compute("unrelated-books") }
        }) Assert.IsFalse(CharacterCreationCompleteProfileExecution.SupportsDomain(changed, source, D.Books));
    }

    [TestMethod]
    public void Complete386_Changed_or_borrowed_authority_and_receipts_cannot_create_execution()
    {
        using var context = Context332();
        var inputs = LoadConsumption(context);
        var request = Request386(inputs);
        var authority = CharacterCreationCompleteAssessmentService.FromFullAuthority(inputs, request);
        var execution = CharacterCreationCompleteProfileExecution.FromFull(inputs, request, authority);
        Assert.IsNotNull(execution);
        string drift = CharacterCreationFinalizationDigest.Compute("different-authority");
        foreach (var changed in new[]
        {
            authority with { InputsSnapshotDigest = drift }, authority with { RawCharacterXmlDigest = drift },
            authority with { SelectedInputsDigest = drift }, authority with { PolicyDigest = drift },
            authority with { RequestDigest = drift }, authority with { SelectionsDigest = drift },
            authority with { SettingsObservationDigest = drift },
            authority with { Obligations = authority.Obligations.Select(row => row with { AuthorityDigest = drift }).ToArray() }
        }) Assert.AreEqual(0, execution.EvaluationsFor(changed).Count);
        var review = CharacterCreationCompletionReviewService.Review(inputs, request).Value!;
        var receiptOnly = CharacterCreationCompleteAssessmentService.AfterEvaluation(authority,
            JsonSerializer.Deserialize<CharacterCreationPolicyConsumption>(JsonSerializer.Serialize(review.PolicyConsumption)), true);
        foreach (var domain in new[] { D.Profile, D.Books })
            Assert.AreEqual(C.Unresolved, Domain386(receiptOnly, domain).Coverage);

        foreach (var changedPolicy in new[]
        {
            inputs.EffectivePolicy! with { EnabledSourcebooks = ["HT", "SR5"] },
            inputs.EffectivePolicy! with { BooksInputsDigest = drift },
            inputs.EffectivePolicy! with { ProfileInputsDigest = drift }
        })
        {
            var changed = WithPolicy(inputs, changedPolicy);
            Assert.IsNull(CharacterCreationCompleteProfileExecution.FromFull(changed, Request386(changed), authority));
        }
        using var other = ReadyContext.Create(false, amendSettings: settings => settings.SetElementValue("name", "Different resolved profile"));
        var otherInputs = LoadConsumption(other);
        Assert.IsNull(CharacterCreationCompleteProfileExecution.FromFull(otherInputs, Request386(otherInputs), authority));
        var borrowed = inputs with { Magic = inputs.Magic with
            { Authority = inputs.Magic.Authority with { MysticAdeptPowerPointPolicy = otherInputs.Magic.Authority.MysticAdeptPowerPointPolicy } } };
        borrowed = borrowed with { SnapshotDigest = CharacterCreationCompletionReviewRules.ComputeInputsDigest(borrowed) };
        Assert.IsNull(CharacterCreationCompleteProfileExecution.FromFull(borrowed, Request386(borrowed), authority));
    }

    [TestMethod]
    public void Complete386_Selected_route_rejects_resealed_profile_and_book_mismatches()
    {
        using var context = Context332();
        var inputs = LoadConsumption(context);
        var request = Request386(inputs);
        var original = context.Store.Get(context.WorkspaceId).Value!;
        Assert.IsTrue(CharacterCreationCompletionBootstrapSnapshot.TryCapture(
            context.Resolver.TryCreateContext(original.Document.Content)!, original.Document.Content, out var bootstrap));
        var capture = CharacterCreationSelectedCompletionEvaluator.Capture(original, bootstrap, inputs, request);
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, capture.Outcome, string.Join(",", capture.Blockers));
        Assert.IsTrue(CharacterCreationCompletionReplayCodec.TryEncode(bootstrap, capture.Value!, out var archive));
        Assert.IsTrue(CharacterCreationCompletionReplayCodec.TryDecode(archive, out _, out var cold));
        var selections = CharacterCreationCompletionPreservationRules.SnapshotOriginal(inputs);
        var effects = inputs.Contacts.OriginalEffects;
        var authority = CharacterCreationCompleteAssessmentService.FromSelectedAuthority(cold!, request, selections, effects);
        Assert.IsNotNull(CharacterCreationCompleteProfileExecution.FromSelected(cold!, request, selections, effects, authority));
        string drift = CharacterCreationFinalizationDigest.Compute("unrelated-profile-or-books");
        foreach (var policy in new[]
        {
            cold!.EffectivePolicy! with { EnabledSourcebooks = ["HT", "SR5"] },
            cold.EffectivePolicy! with { EnabledSourcebooks = ["SR5", "SR5"] },
            cold.EffectivePolicy! with { BooksInputsDigest = drift },
            cold.EffectivePolicy! with { ProfileInputsDigest = drift }
        })
        {
            var sealedPolicy = policy with { PolicyDigest = CharacterCreationEffectivePolicyContext.ComputeDigest(policy) };
            var movedRequest = request with { EffectivePolicyDigest = sealedPolicy.PolicyDigest };
            var forged = cold with { EffectivePolicy = sealedPolicy, ProposalDigest = CharacterCreationFinalizationDigest.Compute(movedRequest) };
            forged = forged with { WitnessDigest = CharacterCreationSelectedCompletionEvaluator.ComputeWitnessDigest(forged) };
            Assert.IsNull(CharacterCreationCompleteProfileExecution.FromSelected(forged, movedRequest, selections, effects, authority));
            Assert.IsNull(CharacterCreationSelectedCompletionEvaluator.Replay(original, bootstrap, forged, movedRequest).Value);
        }
        var source = cold!.Magic.MysticAdeptPowerPointPolicy!;
        var changedXml = XElement.Parse(source.CanonicalSourceXml, LoadOptions.PreserveWhitespace);
        changedXml.SetElementValue("name", "Changed retained profile");
        Assert.IsTrue(CharacterCreationMysticAdeptPowerPointRules.TryCreatePolicy(source.SettingsProfileId,
            source.SettingsInputsDigest, changedXml.ToString(SaveOptions.DisableFormatting), out var changedSource));
        foreach (var value in new[] { null, changedSource, source with { CanonicalSourceXml = "<setting>" } })
        {
            var forged = cold with { Magic = cold.Magic with { MysticAdeptPowerPointPolicy = value } };
            forged = forged with { WitnessDigest = CharacterCreationSelectedCompletionEvaluator.ComputeWitnessDigest(forged) };
            Assert.IsNull(CharacterCreationCompleteProfileExecution.FromSelected(forged, request, selections, effects, authority));
            Assert.IsNull(CharacterCreationSelectedCompletionEvaluator.Replay(original, bootstrap, forged, request).Value);
        }
    }

    [TestMethod]
    [DataRow(CharacterCreationCompleteAssessment.SchemaV1)]
    [DataRow(CharacterCreationCompleteAssessment.SchemaV2)]
    [DataRow(CharacterCreationCompleteAssessment.SchemaV3)]
    public void Complete386_Historical_profile_and_books_obligation_bytes_stay_unchanged(string schema)
    {
        using var context = Context332();
        var inputs = LoadConsumption(context);
        var request = Request386(inputs) with { CompleteAssessmentSchema = schema };
        var authority = CharacterCreationCompleteAssessmentService.FromFullAuthority(inputs, request);
        Assert.IsNull(CharacterCreationCompleteProfileExecution.FromFull(inputs, request, authority));
        foreach (var domain in new[] { D.Profile, D.Books })
        {
            var source = inputs.EffectivePolicy!.Domains.Single(row => row.Domain == domain);
            var historical = new CharacterCreationCompleteObligation(K.PolicyDomain, "domain:" + domain,
                E.Unsupported, C.Pending, R.SourceSemanticsUnproven, CharacterCreationFinalizationDigest.Compute(source))
                { Domain = domain };
            Assert.AreEqual(JsonSerializer.Serialize(historical), JsonSerializer.Serialize(Domain386(authority, domain)));
        }
        var before = CharacterCreationCompletionReviewService.Review(inputs, request);
        Assert.AreEqual(CharacterCreationFoundationOutcomes.Success, before.Outcome, string.Join(",", before.Blockers));
        string bytes = JsonSerializer.Serialize(before.Value);
        CharacterCreationCompletionReviewService.Review(inputs, Request386(inputs));
        Assert.AreEqual(bytes, JsonSerializer.Serialize(CharacterCreationCompletionReviewService.Review(inputs, request).Value));
        foreach (var domain in new[] { D.Profile, D.Books })
            Assert.AreEqual(C.Unresolved, Domain386(before.Value!.CompleteAssessment!, domain).Coverage);
    }
}
