using System.Collections;
using System.Reflection;
using Chummer.Application.Characters;
using Chummer.Application.Workspaces;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Workspaces;
using Chummer.Infrastructure.Files;
using Chummer.Infrastructure.Xml;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

public sealed partial class CharacterCreationRuleSourceCaptureTests
{
    private sealed class CountedReceipts0730 : IReadOnlyList<CharacterCreationSkillsReceipt>
    {
        internal readonly List<CharacterCreationSkillsReceipt> Values = [null!];
        internal int Enumerations;
        public int Count => Values.Count;
        public CharacterCreationSkillsReceipt this[int index] => Values[index];
        public IEnumerator<CharacterCreationSkillsReceipt> GetEnumerator()
        {
            Enumerations++;
            return Values.GetEnumerator();
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [TestMethod]
    public void MutableBinding0730_fresh_auxiliary_observation_is_serialized_once_and_preserves_wire_bytes()
    {
        using var fixture = new Fixture();
        var rows = new CountedReceipts0730();
        var current = MutableCurrent0730(fixture, rows, []);
        byte[] cold = BindingJson0730(current);
        var resolution = Resolution9965(current);
        using (BeginEvaluation9965(resolution, current, out _))
        {
            Assert.IsTrue(current.IsUnchanged);
            Assert.IsTrue(current.IsUnchanged);
            rows.Enumerations = 0;
            Assert.IsTrue(current.IsUnchanged);
            Assert.AreEqual(1, rows.Enumerations, "Each warm check must still visit the mutable auxiliary list once.");
            CollectionAssert.AreEqual(cold, BindingJson0730(current));
        }
        CollectionAssert.AreEqual(cold, BindingJson0730(current));
        rows.Enumerations = 0;
        Assert.IsTrue(current.IsUnchanged);
        Assert.AreEqual(2, rows.Enumerations, "Retired/public observations keep the independent digest and binding reads.");
    }

    [DataTestMethod]
    [DataRow("auxiliary")]
    [DataRow("history")]
    public void MutableBinding0730_changed_graph_is_observed_and_cannot_revive_an_invalidated_evaluation(string changed)
    {
        using var fixture = new Fixture();
        var rows = new CountedReceipts0730();
        var segments = new List<int>();
        var current = MutableCurrent0730(fixture, rows, segments);
        var lifetime = BeginEvaluation9965(Resolution9965(current), current, out var source);
        try
        {
            Assert.IsTrue(current.IsUnchanged);
            Assert.IsTrue(current.IsUnchanged);
            if (changed == "auxiliary") rows.Values.Add(null!); else segments.Add(7);
            Assert.IsFalse(current.IsUnchanged);
            var evaluation = typeof(CharacterCurrentRuleEnvironmentContext)
                .GetProperty("RetainedEvaluation2764", Private9965)!.GetValue(current)!;
            bool Allows() => (bool)evaluation.GetType().GetMethod("Allows", Private9965)!
                .Invoke(evaluation, [current, source])!;
            Assert.IsFalse(Allows());
            if (changed == "auxiliary") rows.Values.RemoveAt(1); else segments.Clear();
            Assert.IsFalse(Allows(), "Restoring caller-owned bytes must not revive the invalidated lifetime.");
            Assert.ThrowsExactly<InvalidOperationException>(lifetime.Dispose);
        }
        finally { lifetime.Dispose(); }
    }

    private static CharacterCurrentRuleEnvironmentContext MutableCurrent0730(Fixture fixture,
        CountedReceipts0730 rows, List<int> segments)
    {
        // Null receipt entries are deliberately invalid action data. This tests
        // complete mutable observation, never admission or execution of a receipt.
        var document = new WorkspaceDocument(fixture.Character, "sr5");
        document = document with { State = document.State with
            { AuxiliaryState = new(CharacterCreationSkillsReceipts: rows) } };
        var stored = new WorkspaceStoredDocument(new("mutable-binding0730"), document, 1, 1, DateTimeOffset.UnixEpoch)
            { DelegatedGmHistorySegmentStarts = segments };
        var current = CharacterCurrentRuleEnvironmentAdmission.CreateCurrentEnvironmentContext(stored,
            Capture9965(fixture), new XmlCharacterFileQueries(new CharacterFileService()));
        Assert.IsNotNull(current);
        return current;
    }

    private static byte[] BindingJson0730(CharacterCurrentRuleEnvironmentContext current)
    {
        using var snapshot = (IDisposable)typeof(CharacterCurrentRuleEnvironmentContext)
            .GetMethod("SerializeMutableBinding", Private9965)!.Invoke(current, [null])!;
        return ((ReadOnlyMemory<byte>)snapshot.GetType().GetMethod("GetCapturedJson", Private9965)!
            .Invoke(snapshot, null)!).ToArray();
    }
}
