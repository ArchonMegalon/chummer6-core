using System.Reflection;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class CharacterCreationContactsRuntimeIdentityTests
{
    private const string Revision = "chummer.core.sr5-creation-contacts/v1";
    private const string Rules = "sha256:403acaea14bdf1022c537d693c3ed677915d08c35bebd78b9d9a85d42eed8c61";
    private const string PersistedAndroid = "sha256:2d2604dc09a813e42ce45993af1c79d78faade22ede8e32c7af933f54537997b";
    private const string HistoricalHosted = "sha256:43e8807fa34327c909ce1efd5864c36a3e8b29af89c0f11a5c4fefbda1790891";
    private const BindingFlags PrivateStatic = BindingFlags.Static | BindingFlags.NonPublic;

    [TestMethod]
    public void Current_semantics_preserve_persisted_Android_without_accepting_hosted_review_identity()
    {
        var type = typeof(CharacterCreationContactsAuthorityEvaluator);
        Assert.AreEqual(Rules, type.GetProperty("RulesDigest", PrivateStatic)!.GetValue(null));
        Assert.AreEqual(PersistedAndroid, type.GetProperty("RuntimeDigest", PrivateStatic)!.GetValue(null));
        Assert.AreNotEqual(HistoricalHosted, type.GetProperty("RuntimeDigest", PrivateStatic)!.GetValue(null));
        Assert.AreEqual(PersistedAndroid, Identity(CharacterCreationContactsSchemas.RuntimeV1, Revision, Rules));
    }

    [TestMethod]
    public void Changed_rules_schema_or_evaluator_revision_do_not_inherit_v1_compatibility()
    {
        string[] changed =
        [
            Identity(CharacterCreationContactsSchemas.RuntimeV1, Revision, "sha256:" + new string('a', 64)),
            Identity(CharacterCreationContactsSchemas.RuntimeV1, Revision + ".changed", Rules),
            Identity(CharacterCreationContactsSchemas.RuntimeV1 + ".changed", Revision, Rules)
        ];
        Assert.AreEqual(changed.Length, changed.Distinct(StringComparer.Ordinal).Count());
        foreach (string value in changed)
        {
            Assert.AreNotEqual(PersistedAndroid, value);
            Assert.AreNotEqual(HistoricalHosted, value);
            Assert.AreEqual(71, value.Length);
        }
    }

    private static string Identity(string schema, string revision, string rules)
        => (string)typeof(CharacterCreationContactsAuthorityEvaluator)
            .GetMethod("ComputeRuntimeDigest", PrivateStatic)!.Invoke(null, [schema, revision, rules])!;
}
