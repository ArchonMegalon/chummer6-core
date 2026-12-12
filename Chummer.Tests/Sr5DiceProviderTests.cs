using Chummer.Rulesets.Sr5;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class Sr5DiceProviderTests
{
    [TestMethod]
    public void Strict_majority_boundaries_preserve_hits_and_critical_glitches()
    {
        (int[] Dice, int Hits, int Ones, bool Glitch, bool Critical)[] cases =
        [
            ([], 0, 0, false, false),
            ([1], 0, 1, true, true),
            ([2], 0, 0, false, false),
            ([5], 1, 0, false, false),
            ([6], 1, 0, false, false),
            ([1, 2], 0, 1, false, false),
            ([1, 5], 1, 1, false, false),
            ([1, 1], 0, 2, true, true),
            ([1, 2, 3], 0, 1, false, false),
            ([1, 1, 2], 0, 2, true, true),
            ([1, 1, 5], 1, 2, true, false),
            ([1, 1, 2, 2], 0, 2, false, false),
            ([1, 1, 5, 6], 2, 2, false, false),
            ([1, 1, 1, 2], 0, 3, true, true),
            ([1, 1, 1, 5], 1, 3, true, false),
            ([1, 1, 1, 5, 6], 2, 3, true, false),
            ([1, 1, 1, 2, 3, 4], 0, 3, false, false),
            ([1, 1, 1, 1, 2, 6], 1, 4, true, false),
            ([2, 3, 4, 5, 6], 2, 0, false, false)
        ];
        foreach (var sample in cases)
        {
            int[] original = sample.Dice.ToArray();
            SR5DiceRollResult result = new SR5DiceProvider().Evaluate(sample.Dice);
            Assert.AreEqual(new SR5DiceRollResult(sample.Dice.Length, sample.Hits, sample.Ones,
                sample.Glitch, sample.Critical), result, string.Join(',', sample.Dice));
            Assert.IsTrue(original.SequenceEqual(sample.Dice), "Evaluation must not mutate supplied dice.");
        }
    }

    [TestMethod]
    public void Missing_or_invalid_faces_are_rejected()
    {
        var scorer = new SR5DiceProvider();
        Throws<ArgumentNullException>(() => scorer.Evaluate(null!));
        foreach (int face in new[] { int.MinValue, -1, 0, 7, int.MaxValue })
            Throws<ArgumentOutOfRangeException>(() => scorer.Evaluate([6, face, 1]));
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }
}
