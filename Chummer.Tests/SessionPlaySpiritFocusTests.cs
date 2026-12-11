using System;
using Chummer.Application.Session;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Session;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chummer.Tests;

[TestClass]
public sealed class SessionPlaySpiritFocusTests
{
    private static CharacterSpiritFocusTest10937 Air(int pool) =>
        new(Guid.Parse("692cb679-e6a0-4760-8238-c515fe0301d3"), "Summoning", "Spirit of Air", 4, pool, 2);

    [TestMethod]
    public void Scoped_focus_uses_only_the_increment_over_the_existing_power_focus()
    {
        var sheet = new CharacterSheetDerivedSection([], [new("summoning", "Summoning", "MAG", 2, 6, null)],
            new(8, 1, 1, 4, 4, 0, 0, 0, 0, true, "Physical", "Physical"), 6, 4, 4, 4, 6m, null)
        { SpiritFocusTests = [Air(8)] };
        var evidence = new SessionPlaySustainingAuthority("", [], [], 0, false, [],
            new(8, [new("summoning", 8, true)], 8, 8));

        var captured = SessionPlaySpiritFocus11098.Capture(sheet, evidence.Basis.Skills);
        Assert.AreEqual(10, captured.SpiritFocusTests![0].UnpenalizedDicePool);
        Assert.AreEqual(5, SessionPlaySpiritFocus11098.Project(captured.SpiritFocusTests, -3, -2)![0].DicePool);
        Assert.AreEqual(6, sheet.Skills[0].DicePool);
    }

    [TestMethod]
    public void Recovering_from_a_zero_pool_reapplies_penalties_to_the_signed_basis()
    {
        var source = Air(0) with { UnpenalizedDicePool = 3 };
        var wounded = SessionPlaySpiritFocus11098.Project([source], -4, -2);
        Assert.AreEqual(0, wounded![0].DicePool);
        var recovered = SessionPlaySpiritFocus11098.Project(wounded, 0, -2);
        Assert.AreEqual(1, recovered![0].DicePool);
    }

    [TestMethod]
    public void Replaying_a_historical_focus_preserves_the_saved_row_without_assigning_a_live_pool()
    {
        var saved = Air(8);
        var replayed = SessionPlaySpiritFocus11098.Project([saved], -2, 0);
        Assert.AreEqual(saved, replayed![0]);
        Assert.IsNull(replayed[0].UnpenalizedDicePool);
    }
}
