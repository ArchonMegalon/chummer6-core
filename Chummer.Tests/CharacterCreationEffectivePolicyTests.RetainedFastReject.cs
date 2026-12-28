using System.Collections;
using System.Xml.Linq;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ReadyRetained = Chummer.Tests.CharacterCreationFinalizationServiceTests.ReadyContext;

namespace Chummer.Tests;

public sealed partial class CharacterCreationEffectivePolicyTests
{
    [TestMethod]
    public void RetainedFastReject_ineligible_leaves_do_not_enumerate_validation_inputs()
    {
        WithRetainedFastReject((invocation, magic, profile, invocationReads, magicReads) =>
        {
            foreach (bool sr5 in new[] { false, true })
            {
                string[] fields = sr5 ? RetainedFastRejectSr5Fields : RetainedFastRejectNativeFields;
                foreach (string field in fields)
                {
                    var identity = RetainedFastRejectIdentity.For(profile, profile.Descendants(field).Single(), sr5);
                    // A real bound positive also proves that both probes observe digest work.
                    invocationReads.Enumerations = magicReads.Enumerations = 0;
                    AssertRetainedFastRejectSuccess(invocation, magic, identity);
                    Assert.IsTrue(invocationReads.Enumerations > 0);
                    Assert.IsTrue(magicReads.Enumerations > 0);

                    foreach (var mismatch in new[]
                    {
                        identity with { ProfileDigest = CharacterCreationFinalizationDigest.Compute("other-profile") },
                        identity with { Path = identity.Path + "/missing[0]" },
                        identity with { Field = identity.Field.ToUpperInvariant() },
                        identity with { LeafDigest = CharacterCreationFinalizationDigest.Compute("other-leaf") },
                        identity with { RawValue = identity.RawValue + " " }
                    })
                    {
                        invocationReads.Enumerations = magicReads.Enumerations = 0;
                        AssertRetainedFastRejectFailure(invocation, magic, mismatch);
                        Assert.AreEqual(0, invocationReads.Enumerations, mismatch.ToString());
                        Assert.AreEqual(0, magicReads.Enumerations, mismatch.ToString());
                    }
                }

                // Exercise actual unrelated settings, including the other reader's leaves.
                foreach (var leaf in profile.Descendants().Where(node => !node.HasElements
                    && !fields.Contains(node.Name.LocalName, StringComparer.Ordinal)))
                {
                    invocationReads.Enumerations = magicReads.Enumerations = 0;
                    var identity = RetainedFastRejectIdentity.For(profile, leaf, sr5);
                    AssertRetainedFastRejectFailure(invocation, magic, identity);
                    Assert.AreEqual(0, invocationReads.Enumerations, identity.Path);
                    Assert.AreEqual(0, magicReads.Enumerations, identity.Path);
                }
            }
        });
    }

    [TestMethod]
    public void RetainedFastReject_eligible_reads_revalidate_mutation_and_refuse_invocation_copies()
    {
        WithRetainedFastReject((invocation, magic, profile, invocationReads, magicReads) =>
        {
            var workspace = typeof(CharacterCreationRuleSourceScopeInvocation)
                .GetProperty(nameof(invocation.WorkspaceId718))!;
            object? originalWorkspace = workspace.GetValue(invocation);
            Assert.IsNotNull(originalWorkspace);
            var consumers = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string scope in new[] { "profile", "metatypes", "priorities", "lifestyles",
                "traditions", "streams", "powers", "spells", "complexforms", "weapons", "armor" })
                if (invocation.TryGetCompletedConsumer(scope, out var digest)) consumers.Add(scope, digest);
            var copy = new CharacterCreationRuleSourceScopeInvocation(invocation.PolicyDigest,
                invocation.CaptureDigest, invocation.RequestDigest, invocation.GraphDigest,
                consumers, invocation.CompiledEffects);
            foreach (var property in typeof(CharacterCreationRuleSourceScopeInvocation).GetProperties().Where(row => row.CanWrite))
                property.SetValue(copy, property.GetValue(invocation));

            foreach (bool sr5 in new[] { false, true })
            foreach (string field in sr5 ? RetainedFastRejectSr5Fields : RetainedFastRejectNativeFields)
            {
                var identity = RetainedFastRejectIdentity.For(profile, profile.Descendants(field).Single(), sr5);
                var expected = AssertRetainedFastRejectSuccess(invocation, magic, identity);
                int previousInvocationReads = invocationReads.Enumerations, previousMagicReads = magicReads.Enumerations;
                Assert.AreEqual(expected, AssertRetainedFastRejectSuccess(invocation, magic, identity));
                Assert.IsTrue(invocationReads.Enumerations > previousInvocationReads);
                Assert.IsTrue(magicReads.Enumerations > previousMagicReads);
                AssertRetainedFastRejectFailure(copy, magic, identity);

                try
                {
                    workspace.SetValue(invocation, null);
                    AssertRetainedFastRejectFailure(invocation, magic, identity);
                }
                finally { workspace.SetValue(invocation, originalWorkspace); }
                Assert.AreEqual(expected, AssertRetainedFastRejectSuccess(invocation, magic, identity));

                // Mutate the same authority's nested collection after a successful read.
                // Its advertised AuthorityDigest and object identity remain unchanged.
                magicReads.Items.Add("changed-source-anchor");
                try { AssertRetainedFastRejectFailure(invocation, magic, identity); }
                finally { magicReads.Items.RemoveAt(magicReads.Items.Count - 1); }
                Assert.AreEqual(expected, AssertRetainedFastRejectSuccess(invocation, magic, identity));
            }
        });
    }

    private static readonly string[] RetainedFastRejectNativeFields =
        ["nosinglearmorencumbrance", "extendanydetectionspell", "allowskilldicerolling", "allowtechnomancerschooling"];
    private static readonly string[] RetainedFastRejectSr5Fields =
        ["karmaimprovecomplexform", "karmacomplexformoption", "karmacomplexformskillsoft"];

    private static void WithRetainedFastReject(Action<CharacterCreationRuleSourceScopeInvocation,
        CharacterCreationMagicResonanceAuthority, XElement, RetainedFastRejectReads<CharacterCreationLifestyleProjection>,
        RetainedFastRejectReads<string>> check)
    {
        // Existing source-observation fixture: bind through the real review consumers,
        // with no Finish, save/reopen, private table injection or manufactured authority.
        using var context = ReadyRetained.Create(includeGearReview: true, amendSettings: profile =>
        {
            foreach (string field in RetainedFastRejectNativeFields) profile.SetElementValue(field, "False");
            foreach (string field in RetainedFastRejectSr5Fields) profile.Element("karmacost")!.SetElementValue(field, "1");
        });
        byte[] before = File.ReadAllBytes(Record418(context));
        var prepared = PrepareProfileSourcebooks935(context, v4: true, books: true);
        var request = SourcebookRequest800(prepared.Inputs) with
        {
            ProfileSettingsExecutionSchema = CharacterCreationCompletionReviewSchemas.ProfileSettingsExecutionV1,
            LifecycleResultSchema = CharacterCreationCompletionReviewSchemas.LifecycleResultV1
        };
        var observed = ObserveSources839(context, prepared, request);
        var invocation = observed.Capture.Invocations.Single();
        Assert.IsTrue(invocation.HasLifecycleResultV1);
        Assert.IsNotNull(invocation.Lifestyles718);
        var originalLifestyles = invocation.Lifestyles718;
        var invocationReads = new RetainedFastRejectReads<CharacterCreationLifestyleProjection>(originalLifestyles!);
        var magicReads = new RetainedFastRejectReads<string>(prepared.Inputs.Magic.Authority.SourceAnchorIds);
        var magic = prepared.Inputs.Magic.Authority with { SourceAnchorIds = magicReads };
        var profile = XElement.Parse(magic.MysticAdeptPowerPointPolicy!.CanonicalSourceXml, LoadOptions.PreserveWhitespace);
        var lifestyles = typeof(CharacterCreationRuleSourceScopeInvocation).GetProperty(nameof(invocation.Lifestyles718))!;
        try
        {
            lifestyles.SetValue(invocation, invocationReads);
            check(invocation, magic, profile, invocationReads, magicReads);
        }
        finally { lifestyles.SetValue(invocation, originalLifestyles); }
        CollectionAssert.AreEqual(before, File.ReadAllBytes(Record418(context)));
    }

    private sealed record RetainedFastRejectIdentity(bool Sr5, string ProfileDigest, string Path,
        string Field, string LeafDigest, string RawValue)
    {
        internal static RetainedFastRejectIdentity For(XElement profile, XElement leaf, bool sr5)
            => new(sr5, CharacterCreationFinalizationDigest.Compute(profile.ToString(SaveOptions.DisableFormatting)),
                RelativePath(profile, leaf), leaf.Name.LocalName,
                CharacterCreationFinalizationDigest.Compute(leaf.ToString(SaveOptions.DisableFormatting)), leaf.Value);

        private static string RelativePath(XElement profile, XElement leaf)
            => ReferenceEquals(profile, leaf) ? string.Empty : RelativePath(profile, leaf.Parent!)
                + "/" + leaf.Name + "[" + leaf.Parent!.Nodes().TakeWhile(node => !ReferenceEquals(node, leaf)).Count() + "]";
    }

    private static bool ReadRetainedFastReject(CharacterCreationRuleSourceScopeInvocation invocation,
        CharacterCreationMagicResonanceAuthority magic, RetainedFastRejectIdentity identity,
        out string? result, out string? execution)
        => identity.Sr5
            ? invocation.TryGetExecutedRetainedSr5Compatibility1241(magic, identity.ProfileDigest, identity.Path,
                identity.Field, identity.LeafDigest, identity.RawValue, out result, out execution)
            : invocation.TryGetExecutedRetainedCompatibility1430(magic, identity.ProfileDigest, identity.Path,
                identity.Field, identity.LeafDigest, identity.RawValue, out result, out execution);

    private static (string Result, string Execution) AssertRetainedFastRejectSuccess(
        CharacterCreationRuleSourceScopeInvocation invocation, CharacterCreationMagicResonanceAuthority magic,
        RetainedFastRejectIdentity identity)
    {
        Assert.IsTrue(ReadRetainedFastReject(invocation, magic, identity, out var result, out var execution), identity.Field);
        Assert.IsNotNull(result);
        Assert.AreEqual(CharacterCreationFinalizationDigest.Compute(result), execution);
        return (result, execution!);
    }

    private static void AssertRetainedFastRejectFailure(CharacterCreationRuleSourceScopeInvocation invocation,
        CharacterCreationMagicResonanceAuthority magic, RetainedFastRejectIdentity identity)
    {
        Assert.IsFalse(ReadRetainedFastReject(invocation, magic, identity, out var result, out var execution), identity.Field);
        Assert.IsNull(result);
        Assert.IsNull(execution);
    }

    private sealed class RetainedFastRejectReads<T>(IEnumerable<T> items) : IReadOnlyList<T>
    {
        internal List<T> Items { get; } = items.ToList();
        internal int Enumerations { get; set; }
        public int Count => Items.Count;
        public T this[int index] => Items[index];
        public IEnumerator<T> GetEnumerator()
        {
            Enumerations++;
            return Items.GetEnumerator();
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
