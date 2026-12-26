using System.Collections;
using System.Reflection;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class CharacterCreationProfileSettingNegativeIndexTests
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private const BindingFlags PrivateStatic = BindingFlags.Static | BindingFlags.NonPublic;
    private const string ProfileId = "ea45e431-9991-48d0-a429-4e8ac892cf19";
    private const string Leaves = "<gameplayoptionname>Standard</gameplayoptionname><nuyenformat>#,0.00</nuyenformat>"
        + "<essenceformat>0.00</essenceformat><esslossreducesmaximumonly>true</esslossreducesmaximumonly>"
        + "<specialkarmacostbasedonshownvalue>false</specialkarmacostbasedonshownvalue>"
        + "<donotroundessenceinternally>false</donotroundessenceinternally>"
        + "<unclampattributeminimum>false</unclampattributeminimum><unrelated>value</unrelated>";

    private sealed record Fixture(CharacterCreationMysticAdeptPowerPointPolicy Source,
        CharacterCreationEffectivePolicyContext Policy);
    private sealed record Classification(string? Metadata, bool EssenceFormat, bool EssenceControl);
    private static readonly Classification Rejected = new(null, false, false);

    [TestMethod]
    [DataRow(CharacterCreationSettingsObservation.SchemaV1)]
    [DataRow(CharacterCreationSettingsObservation.SchemaV2)]
    public void Cold_and_warm_inventory_agree_and_repeated_unrelated_leaves_do_not_reparse(string schema)
    {
        var fixture = Create(Leaves + string.Concat(Enumerable.Range(0, 146)
            .Select(i => $"<unrelated{i}>value{i}</unrelated{i}>")), schema);
        var settings = fixture.Policy.SettingObservations!.Settings;
        var cold = settings.Select(row => Classify(fixture, row)).ToArray();
        Assert.IsTrue(cold.Any(row => row.Metadata == "gameplayoptionname"));
        Assert.IsTrue(cold.Any(row => row.Metadata == "nuyenformat"));
        Assert.IsTrue(cold.Any(row => row.EssenceFormat));
        Assert.AreEqual(4, cold.Count(row => row.EssenceControl));
        using var operation = CharacterCreationCompletionDraftTransaction.BeginValidationOperation();
        for (int i = 0; i < settings.Count; i++) Assert.AreEqual(cold[i], Classify(fixture, settings[i]));
        Assert.AreEqual(1, Stats(operation).Count);
        int parses = Stats(operation).Parses;
        for (int pass = 0; pass < 3; pass++)
            for (int i = 0; i < settings.Count; i++)
                if (cold[i] == Rejected) Assert.AreEqual(Rejected, Classify(fixture, settings[i]));
        Assert.AreEqual(parses, Stats(operation).Parses,
            "Every candidate XML load is counted, including the cold predicates after the prefilter.");

        // A possible match must still enter the original parser and all admission
        // checks on every use. The Essence format is also a metadata candidate.
        foreach (var (field, expectedParses) in new[]
                 { ("gameplayoptionname", 1), ("nuyenformat", 1), ("essenceformat", 2), ("esslossreducesmaximumonly", 1) })
        {
            var setting = Setting(fixture, field);
            var expected = Classify(fixture, setting);
            int before = Stats(operation).Parses;
            Assert.AreEqual(expected, Classify(fixture, setting));
            Assert.AreEqual(before + expectedParses, Stats(operation).Parses, field);
        }
    }

    [TestMethod]
    public void Negative_only_operation_parses_once_and_uses_exact_text_instead_of_identity_or_length()
    {
        var old = Create("<xuyenformat>0.00</xuyenformat><unrelated>value</unrelated>");
        var changed = FromXml(old.Source.CanonicalSourceXml.Replace("xuyenformat", "nuyenformat", StringComparison.Ordinal));
        Assert.AreEqual(old.Source.CanonicalSourceXml.Length, changed.Source.CanonicalSourceXml.Length);
        var oldRow = Setting(old, "xuyenformat");
        var changedRow = Setting(changed, "nuyenformat");
        Assert.AreEqual(Rejected, Classify(old, oldRow));
        Assert.AreEqual(new Classification("nuyenformat", false, false), Classify(changed, changedRow));
        using var operation = CharacterCreationCompletionDraftTransaction.BeginValidationOperation();
        for (int i = 0; i < 10; i++) Assert.AreEqual(Rejected, Classify(old, oldRow));
        Assert.AreEqual((1, old.Source.CanonicalSourceXml.Length, 1), Stats(operation));

        string copiedXml = new(old.Source.CanonicalSourceXml.ToCharArray());
        Assert.AreNotSame(copiedXml, old.Source.CanonicalSourceXml);
        Assert.AreEqual(Rejected, Classify(old with { Source = old.Source with { CanonicalSourceXml = copiedXml } }, oldRow));
        Assert.AreEqual(1, Stats(operation).Parses);
        Assert.AreEqual(new Classification("nuyenformat", false, false), Classify(changed, changedRow));
        Assert.AreEqual(2, Stats(operation).Count);
        Assert.AreEqual(Rejected, Classify(changed with
        {
            Source = old.Source with { CanonicalSourceXml = changed.Source.CanonicalSourceXml }
        }, changedRow), "New XML cannot borrow the old policy digests even when its length is unchanged.");
        Assert.AreEqual(Rejected, Classify(changed, oldRow));
        Assert.AreEqual(Rejected, Classify(old, changedRow));
    }

    [TestMethod]
    [DataRow("<setting>")]
    [DataRow("<setting /><setting />")]
    [DataRow("<settings />")]
    [DataRow("<setting xmlns='urn:other'><nuyenformat>0</nuyenformat></setting>")]
    [DataRow("<!DOCTYPE setting [<!ENTITY value '0'>]><setting><nuyenformat>&value;</nuyenformat></setting>")]
    [DataRow("<!DOCTYPE setting SYSTEM 'file:///unavailable-profile.dtd'><setting />")]
    public void Malformed_and_DTD_sources_remain_rejected_cold_and_warm(string xml)
    {
        var valid = Create();
        var fixture = valid with { Source = valid.Source with { CanonicalSourceXml = xml } };
        var setting = Setting(valid, "nuyenformat");
        Assert.AreEqual(Rejected, Classify(fixture, setting));
        using var operation = CharacterCreationCompletionDraftTransaction.BeginValidationOperation();
        for (int i = 0; i < 4; i++) Assert.AreEqual(Rejected, Classify(fixture, setting));
        Assert.AreEqual((1, xml.Length, 1), Stats(operation));
    }

    [TestMethod]
    [DataRow("gameplayoptionname")]
    [DataRow("nuyenformat")]
    [DataRow("essenceformat")]
    [DataRow("esslossreducesmaximumonly")]
    public void Leaf_shapes_namespaces_duplicates_and_ambiguity_preserve_cold_classification(string field)
    {
        var basis = Create();
        foreach (string shape in new[] { "plain", "whitespace", "empty", "attribute", "nested", "comment",
                     "cdata", "mixed-cdata", "duplicate", "qualified", "qualified-shadow", "instruction", "root-attribute" })
        {
            var profile = XElement.Parse(basis.Source.CanonicalSourceXml, LoadOptions.PreserveWhitespace);
            var leaf = profile.Element(field)!;
            switch (shape)
            {
                case "whitespace": leaf.Value = "   "; break;
                case "empty": leaf.RemoveNodes(); break;
                case "attribute": leaf.SetAttributeValue("extra", "value"); break;
                case "nested": leaf.ReplaceNodes(new XElement("nested", leaf.Value)); break;
                case "comment": leaf.Add(new XComment("comment")); break;
                case "cdata": leaf.ReplaceNodes(new XCData(leaf.Value)); break;
                case "mixed-cdata": leaf.Add(new XCData("suffix")); break;
                case "duplicate": profile.Add(new XElement(leaf)); break;
                case "qualified": leaf.Name = XName.Get(field, "urn:other"); break;
                case "qualified-shadow": profile.Add(new XElement(XName.Get(field, "urn:other"), leaf.Value)); break;
                case "instruction": leaf.Add(new XProcessingInstruction("candidate", "value")); break;
                case "root-attribute": profile.SetAttributeValue("extra", "value"); break;
            }
            var fixture = FromXml(profile.ToString(SaveOptions.DisableFormatting), allowInvalidSource: true);
            var settings = fixture.Policy.SettingObservations!.Settings;
            var cold = settings.Select(row => Classify(fixture, row)).ToArray();
            using var operation = CharacterCreationCompletionDraftTransaction.BeginValidationOperation();
            for (int pass = 0; pass < 2; pass++)
                for (int i = 0; i < settings.Count; i++)
                    Assert.AreEqual(cold[i], Classify(fixture, settings[i]), field + ":" + shape);
            if (shape == "whitespace" && field == "essenceformat")
                Assert.AreEqual(new Classification(null, true, false), Classify(fixture, Setting(fixture, field)),
                    "Essence format accepts plain whitespace at classification; metadata does not.");
        }
    }

    [TestMethod]
    public void Invalid_control_sibling_rejects_all_controls_but_does_not_hide_metadata_or_format()
    {
        var fixture = Create(Leaves.Replace("<unclampattributeminimum>false", "<unclampattributeminimum>invalid", StringComparison.Ordinal));
        var control = Setting(fixture, "esslossreducesmaximumonly");
        var format = Setting(fixture, "essenceformat");
        var metadata = Setting(fixture, "gameplayoptionname");
        Assert.AreEqual(Rejected, Classify(fixture, control));
        using var operation = CharacterCreationCompletionDraftTransaction.BeginValidationOperation();
        for (int pass = 0; pass < 2; pass++)
        {
            Assert.AreEqual(Rejected, Classify(fixture, control));
            Assert.AreEqual(new Classification("essenceformat", true, false), Classify(fixture, format));
            Assert.AreEqual(new Classification("gameplayoptionname", false, false), Classify(fixture, metadata));
        }
    }

    [TestMethod]
    [DataRow("gameplayoptionname")]
    [DataRow("nuyenformat")]
    [DataRow("essenceformat")]
    [DataRow("esslossreducesmaximumonly")]
    public void Warm_possible_matches_recheck_current_source_domain_inventory_and_values(string field)
    {
        var fixture = Create();
        var settings = fixture.Policy.SettingObservations!.Settings.ToList();
        var anchors = fixture.Source.SourceAnchorIds.ToList();
        var domains = fixture.Policy.Domains.ToList();
        var sources = fixture.Policy.Sources.ToList();
        fixture = fixture with
        {
            Source = fixture.Source with { SourceAnchorIds = anchors },
            Policy = fixture.Policy with
            {
                Domains = domains, Sources = sources,
                SettingObservations = fixture.Policy.SettingObservations with { Settings = settings }
            }
        };
        var setting = Setting(fixture, field);
        var expected = Classify(fixture, setting);
        Assert.AreNotEqual(Rejected, expected);
        void Refused(Fixture candidate, CharacterCreationSettingObservation? row = null)
            => Assert.AreEqual(Rejected, Classify(candidate, row ?? setting));

        void CheckMutations()
        {
            string drift = CharacterCreationFinalizationDigest.Compute("mutation");
            var source = fixture.Source;
            foreach (var invalid in new[]
                     {
                         source with { KarmaPerPowerPoint = source.KarmaPerPowerPoint + 1 },
                         source with { SettingsProfileId = source.SettingsProfileId + "other" },
                         source with { SettingsInputsDigest = drift },
                         source with { CanonicalSourceXmlDigest = drift }
                     })
            {
                Refused(fixture with { Source = invalid });
                Refused(fixture with { Source = invalid with
                {
                    PolicyDigest = CharacterCreationMysticAdeptPowerPointRules.ComputePolicyDigest(invalid)
                } });
            }
            Refused(fixture with { Source = source with { PolicyDigest = drift } });
            string anchor = anchors[0];
            anchors[0] += "other";
            Refused(fixture);
            anchors[0] = anchor;
            Assert.AreEqual(expected, Classify(fixture, setting));

            Refused(fixture, setting with { ValueDigest = drift });
            Refused(fixture, setting with { SourceValueDigest = drift });
            Refused(fixture, setting with { SourceValueDigest = null });
            Refused(fixture, setting with { SettingId = setting.SettingId + "other" });
            Refused(fixture, setting with { Key = CharacterCreationObservedSetting.AttributeKarma });
            Refused(fixture, setting with { State = CharacterCreationSettingObservationState.Invalid });
            Assert.AreEqual(Rejected, Classify(fixture, setting, CharacterCreationSettingConsumer.Magic));
            Assert.AreEqual(Rejected, Classify(fixture, setting, null));

            int sibling = settings.FindIndex(row => row == Setting(fixture, "unrelated"));
            var originalSibling = settings[sibling];
            settings[sibling] = originalSibling with { ValueDigest = drift };
            Refused(fixture);
            settings[sibling] = originalSibling;
            settings.Add(setting);
            Refused(fixture);
            settings.RemoveAt(settings.Count - 1);
            settings.Reverse();
            Refused(fixture);
            settings.Reverse();

            var domain = domains[0];
            domains[0] = domain with { Disposition = CharacterCreationPolicyDisposition.Unsupported };
            Refused(fixture);
            domains[0] = domain;
            domains.Add(domain);
            Refused(fixture);
            domains.RemoveAt(domains.Count - 1);
            var profileSource = sources[0];
            sources[0] = profileSource with { ContentDigest = drift };
            Refused(fixture);
            sources[0] = profileSource;
            sources.Add(profileSource);
            Refused(fixture);
            sources.RemoveAt(sources.Count - 1);
            Refused(fixture with { Policy = fixture.Policy with { ProfileInputsDigest = drift } });
            Refused(fixture with { Policy = fixture.Policy with
            {
                SettingObservations = fixture.Policy.SettingObservations with { Schema = "unknown" }
            } });
            Refused(fixture with { Policy = fixture.Policy with
            {
                SettingObservations = fixture.Policy.SettingObservations with { ProfileInputsDigest = drift }
            } });
            Assert.AreEqual(expected, Classify(fixture, setting));
        }
        CheckMutations(); // Original cold path, with no validation operation.
        using var operation = CharacterCreationCompletionDraftTransaction.BeginValidationOperation();
        Assert.AreEqual(expected, Classify(fixture, setting));
        CheckMutations(); // Same refusals after exact source classification is warm.
        Assert.AreEqual(1, Stats(operation).Count, "Only immutable XML, not callers or mutable observations, keys this index.");
    }

    [TestMethod]
    public void Entry_and_character_caps_fall_back_without_changing_supported_results()
    {
        using (var operation = CharacterCreationCompletionDraftTransaction.BeginValidationOperation())
        {
            int retained = 0;
            for (int i = 0; i < 6; i++)
            {
                var fixture = Create(Leaves + $"<extra>{i}</extra>");
                Assert.AreEqual(Rejected, Classify(fixture, Setting(fixture, "unrelated")));
                Assert.AreEqual(new Classification("nuyenformat", false, false), Classify(fixture, Setting(fixture, "nuyenformat")));
                if (i < 4) retained += fixture.Source.CanonicalSourceXml.Length;
                Assert.AreEqual(Math.Min(i + 1, 4), Stats(operation).Count);
                Assert.AreEqual(retained, Stats(operation).Characters);
            }
        }
        using (var operation = CharacterCreationCompletionDraftTransaction.BeginValidationOperation())
        {
            foreach (char fill in new[] { 'a', 'b' })
            {
                var basis = Create();
                string xml = basis.Source.CanonicalSourceXml.Replace("<unrelated>value</unrelated>",
                    "<unrelated>" + new string(fill, 262144 - basis.Source.CanonicalSourceXml.Length + 5)
                        + "</unrelated>", StringComparison.Ordinal);
                Assert.AreEqual(262144, xml.Length);
                var fixture = FromXml(xml);
                Assert.AreEqual(Rejected, Classify(fixture, Setting(fixture, "unrelated")));
            }
            Assert.AreEqual((2, 524288, 2), Stats(operation));
            var small = Create();
            for (int i = 1; i <= 2; i++)
            {
                Assert.AreEqual(Rejected, Classify(small, Setting(small, "unrelated")));
                Assert.AreEqual((2, 524288, 2 + i * 3), Stats(operation));
            }
            Assert.AreEqual(new Classification("essenceformat", true, false), Classify(small, Setting(small, "essenceformat")));
            var oversized = small with { Source = small.Source with { CanonicalSourceXml = new string('x', 262145) } };
            var before = Stats(operation);
            Assert.AreEqual(Rejected, Classify(oversized, Setting(small, "unrelated")));
            Assert.AreEqual(before, Stats(operation));
        }
    }

    [TestMethod]
    public async Task Parallel_entry_scopes_build_independent_indexes_and_release_both()
    {
        using var barrier = new Barrier(2);
        IDisposable ClassifyInOperation()
        {
            var fixture = Create();
            Assert.IsNull(CurrentOperation());
            using var operation = CharacterCreationCompletionDraftTransaction.EnterValidationOperation();
            Assert.IsNotNull(operation);
            Assert.IsNull(CharacterCreationCompletionDraftTransaction.EnterValidationOperation());
            Assert.AreEqual(Rejected, Classify(fixture, Setting(fixture, "unrelated")));
            Assert.IsTrue(barrier.SignalAndWait(TimeSpan.FromSeconds(30)));
            Assert.AreSame(operation, CurrentOperation());
            Assert.AreEqual(1, Stats(operation).Parses);
            return operation;
        }

        var scopes = await Task.WhenAll(Task.Run(ClassifyInOperation), Task.Run(ClassifyInOperation));
        Assert.AreNotSame(scopes[0], scopes[1]);
        foreach (var scope in scopes) Assert.AreEqual((0, 0, 0), Stats(scope));
    }

    [TestMethod]
    public void Index_is_operation_local_and_cleared_on_nested_cancellation_and_disposal()
    {
        var fixture = Create();
        var row = Setting(fixture, "unrelated");
        var previous = CurrentOperation();
        var outer = CharacterCreationCompletionDraftTransaction.BeginValidationOperation();
        using (outer)
        {
            Assert.AreEqual(Rejected, Classify(fixture, row));
            Assert.IsNull(CharacterCreationCompletionDraftTransaction.EnterValidationOperation());
            var saved = Stats(outer);
            var inner = CharacterCreationCompletionDraftTransaction.BeginValidationOperation();
            bool canceled = false;
            try
            {
                using (inner)
                using (var cancellation = new CancellationTokenSource())
                {
                    Assert.AreEqual((0, 0, 0), Stats(inner));
                    Assert.AreEqual(Rejected, Classify(fixture, row));
                    Assert.AreEqual(1, Stats(inner).Parses);
                    cancellation.Cancel();
                    cancellation.Token.ThrowIfCancellationRequested();
                }
            }
            catch (OperationCanceledException) { canceled = true; }
            Assert.IsTrue(canceled);
            Assert.AreEqual((0, 0, 0), Stats(inner));
            Assert.AreSame(outer, CurrentOperation());
            inner.Dispose();
            Assert.AreSame(outer, CurrentOperation());
            Assert.AreEqual(Rejected, Classify(fixture, row));
            Assert.AreEqual(saved, Stats(outer));
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    Assert.IsNull(CurrentOperation());
                    Assert.AreEqual(Rejected, Classify(fixture, row));
                    using var separate = CharacterCreationCompletionDraftTransaction.BeginValidationOperation();
                    Assert.AreEqual((0, 0, 0), Stats(separate));
                    Assert.AreEqual(Rejected, Classify(fixture, row));
                    Assert.AreEqual(1, Stats(separate).Parses);
                }
                catch (Exception error) { failure = error; }
            });
            thread.Start();
            thread.Join();
            Assert.IsNull(failure, failure?.ToString());
            Assert.AreEqual(saved, Stats(outer));
        }
        Assert.AreEqual((0, 0, 0), Stats(outer));
        Assert.AreSame(previous, CurrentOperation());
        Assert.AreEqual(Rejected, Classify(fixture, row));
        Assert.AreEqual((0, 0, 0), Stats(outer));
        using var next = CharacterCreationCompletionDraftTransaction.BeginValidationOperation();
        Assert.AreEqual((0, 0, 0), Stats(next));
        Assert.AreEqual(Rejected, Classify(fixture, row));
        Assert.AreEqual(1, Stats(next).Parses);
    }

    private static Fixture Create(string leaves = Leaves, string schema = CharacterCreationSettingsObservation.SchemaV2)
        => FromXml($"<setting><id>{ProfileId}</id><priorityspellsasadeptpowers>false</priorityspellsasadeptpowers>"
            + "<mysadeptsecondmagattribute>false</mysadeptsecondmagattribute><karmacost><karmamysadpp>5</karmamysadpp></karmacost>"
            + leaves + "</setting>", schema);

    private static Fixture FromXml(string xml, string schema = CharacterCreationSettingsObservation.SchemaV2,
        bool allowInvalidSource = false)
    {
        string inputsDigest = CharacterCreationFinalizationDigest.Compute("negative-index-settings-inputs");
        bool valid = CharacterCreationMysticAdeptPowerPointRules.TryCreatePolicy(ProfileId, inputsDigest, xml, out var source);
        if (!valid)
        {
            Assert.IsTrue(allowInvalidSource, "Fixture source must use the real canonical policy constructor.");
            source = Create().Source with { CanonicalSourceXml = xml };
        }
        string boundDigest = CharacterCreationBootstrapProfiles.BindSettingsInputsDigest(inputsDigest, ProfileId);
        Assert.IsTrue(CharacterCreationSettingsObservation.TryCapture(xml, boundDigest, schema, out var observations));
        var policy = new CharacterCreationEffectivePolicyContext(CharacterCreationEffectivePolicyContext.SchemaV2,
            "sr5", CharacterCreationBuildMethods.Priority, ProfileId, boundDigest, [], null,
            [new(CharacterCreationPolicySourceKind.Rules, 0, "profile", inputsDigest, boundDigest)],
            [new(CharacterCreationPolicyDomain.Profile, CharacterCreationPolicyDisposition.Effective,
                CharacterCreationPolicyReason.ResolvedAuthority)], [], string.Empty)
        { SettingObservations = observations };
        return new(source!, policy with { PolicyDigest = CharacterCreationEffectivePolicyContext.ComputeDigest(policy) });
    }

    private static CharacterCreationSettingObservation Setting(Fixture fixture, string field)
    {
        var leaf = XElement.Parse(fixture.Source.CanonicalSourceXml, LoadOptions.PreserveWhitespace).Element(field)!;
        string digest = CharacterCreationFinalizationDigest.Compute(leaf.ToString(SaveOptions.DisableFormatting));
        return fixture.Policy.SettingObservations!.Settings.Single(row => row.SourceValueDigest == digest);
    }

    private static Classification Classify(Fixture fixture, CharacterCreationSettingObservation setting,
        CharacterCreationSettingConsumer? consumer = CharacterCreationSettingConsumer.None)
    {
        object? Invoke(string method) => typeof(CharacterCreationCompleteRuleSourceExecution)
            .GetMethod(method, PrivateStatic)!.Invoke(null, [fixture.Policy, fixture.Source, setting, consumer]);
        return new((string?)Invoke("MetadataField1209"), (bool)Invoke("IsEssenceSetting1222")!,
            (bool)Invoke("IsEssenceControlSetting")!);
    }

    private static object? CurrentOperation() => typeof(CharacterCreationCompletionDraftTransaction)
        .GetField("currentValidation", PrivateStatic)!.GetValue(null);

    private static (int Count, int Characters, int Parses) Stats(IDisposable operation)
    {
        var index = operation.GetType().GetField("ProfileSettingCandidates", PrivateInstance)!.GetValue(operation)!;
        var entries = (IDictionary)index.GetType().GetField("entries", PrivateInstance)!.GetValue(index)!;
        int characters = (int)index.GetType().GetField("retainedCharacters", PrivateInstance)!.GetValue(index)!;
        int parses = (int)operation.GetType().GetField("ProfileSettingCandidateParses", PrivateInstance)!.GetValue(operation)!;
        return (entries.Count, characters, parses);
    }
}
