using System.Globalization;
using System.Xml.Linq;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Session;
using static Chummer.Application.Session.SessionPlayEncoding;

namespace Chummer.Application.Session;

/// <summary>Canonical nonterminal AI damage, carried by the existing condition-transfer transaction.</summary>
public static class SessionAiConditionTransfer10984
{
    public static void ValidateAuthority(SessionPlayAuthority authority)
    {
        Require(authority.AiCondition10904 is not null, "ai-condition-transfer-authority-required");
        SessionPlayAiCondition10904.Seed(authority, new Dictionary<string, int>());
        var initial = authority.AiCondition10904!.Initial;
        Require(initial.HomeMatrix is not null, "ai-condition-transfer-selected-home-required");
        Require(initial.Core.Filled < initial.Core.Maximum
            && initial.HomeMatrix!.Condition.Filled < initial.HomeMatrix.Condition.Maximum,
            "ai-condition-transfer-terminal-unavailable");
    }

    public static void ValidateReview(SessionConditionTransferReview review)
    {
        Require(review.Condition is null && review.Ammunition is null, "condition-transfer-domain-mismatch");
        ValidateAuthority(review.Canonical.Authority);
        var before = review.Canonical.Authority.AiCondition10904!.Initial;
        var after = review.AiCondition!.Current;
        Require(after is not null && after.HomeMatrix is not null
            && review.AiCondition.InitialDigest.Length == 64 && review.AiCondition.Revision.Length == 64,
            "ai-condition-transfer-review-invalid");
        Require(after!.Core.Filled >= before.Core.Filled && after.Core.Filled < before.Core.Maximum
            && after.HomeMatrix!.Condition.Filled >= before.HomeMatrix!.Condition.Filled
            && after.HomeMatrix.Condition.Filled < before.HomeMatrix.Condition.Maximum,
            "ai-condition-transfer-nonterminal-damage-only");
        var expected = before with {
            Core = before.Core with { Filled = after.Core.Filled },
            HomeMatrix = before.HomeMatrix with { Condition = before.HomeMatrix.Condition with { Filled = after.HomeMatrix.Condition.Filled } },
            WoundModifier = before.IgnoreCoreWounds ? 0
                : checked(Math.Min(0, before.CoreThresholdOffset - after.Core.Filled) / before.WoundThreshold)
        };
        Conflict(after == expected, "ai-condition-transfer-home-or-rules-changed");
    }

    public static void Apply(XElement root, CharacterSheetAiConditionValues before, CharacterSheetAiConditionValues after)
    {
        Conflict(Matches(root, before), "ai-condition-transfer-canonical-fields-changed");
        var home = Home(root, before.HomeMatrix!);
        Set(root, "physicalcmfilled", after.Core.Filled);
        Set(home, "matrixcmfilled", after.HomeMatrix!.Condition.Filled);
        // Native Character.StunCMFilled routes AI writes to HomeNode.MatrixCMFilled.
        // The root Stun backing observation, active commlink and every other owner remain untouched.
    }

    public static bool MatchesHistory(string xml, IReadOnlyList<SessionConditionTransferCanonicalReceipt>? history)
    {
        if (history?.LastOrDefault()?.Intent.Review.AiCondition is not { } ai) return false;
        try { return Matches(WorkspaceSessionPlayAuthorityResolver.Parse(xml), ai.Current); }
        catch (Exception e) when (e is SessionPlayException or InvalidOperationException or ArgumentException or System.Xml.XmlException)
        { return false; }
    }

    private static bool Matches(XElement root, CharacterSheetAiConditionValues condition)
    {
        var home = Home(root, condition.HomeMatrix!);
        return WorkspaceSessionPlayAuthorityResolver.Integer(root, "physicalcmfilled", 0) == condition.Core.Filled
            && WorkspaceSessionPlayAuthorityResolver.Integer(root, "stuncmfilled", 0) == condition.SavedStunBackingFilled
            && WorkspaceSessionPlayAuthorityResolver.Integer(root, "physicalcmoverflow", 0) == 0
            && WorkspaceSessionPlayAuthorityResolver.Integer(home, "matrixcmfilled", 0) == condition.HomeMatrix!.Condition.Filled;
    }

    private static XElement Home(XElement root, CharacterSheetAiHomeMatrix selected)
    {
        Require(root.Name == "character" && selected is not null, "ai-condition-transfer-character-required");
        var homes = root.Descendants("homenode").Where(x => string.Equals(x.Value, "true", StringComparison.OrdinalIgnoreCase)).ToArray();
        Require(homes.Length == 1, "ai-condition-transfer-selected-home-required");
        var home = homes[0].Parent!;
        Conflict(home.Name == "gear" && home.Parent?.Name == "gears" && home.Parent.Parent == root
            && Guid.TryParse(WorkspaceSessionPlayAuthorityResolver.One(home, "guid")?.Value, out var instance) && instance == selected!.OwnerId
            && Guid.TryParse(WorkspaceSessionPlayAuthorityResolver.One(home, "sourceid")?.Value, out var source) && source == selected.SourceId,
            "ai-condition-transfer-home-instance-changed");
        return home;
    }

    private static void Set(XElement node, string name, int value)
    {
        var field = WorkspaceSessionPlayAuthorityResolver.One(node, name);
        if (field is null) node.Add(new XElement(name, value.ToString(CultureInfo.InvariantCulture)));
        else field.Value = value.ToString(CultureInfo.InvariantCulture);
    }
}
