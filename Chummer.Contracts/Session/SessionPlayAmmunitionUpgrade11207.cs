using Chummer.Contracts.Characters;
using Chummer.Contracts.Rulesets;

namespace Chummer.Contracts.Session;

/// <summary>Explicit review of newly available custody on the same immutable saved source.</summary>
public sealed record SessionPlayAmmunitionUpgradeOffer11207(
    SessionPlayAmmunition Ammunition,
    IReadOnlyList<CharacterWeaponFireState> Weapons,
    IReadOnlyDictionary<string, RulesetCapabilityValue> Payload);
