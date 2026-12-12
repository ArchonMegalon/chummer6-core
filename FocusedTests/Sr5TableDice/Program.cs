using Chummer.Tests;

var dice = new Sr5DiceProviderTests();
dice.Strict_majority_boundaries_preserve_hits_and_critical_glitches();
dice.Missing_or_invalid_faces_are_rejected();
var projection = new CharacterSr5TableDiceProjectionTests();
projection.Current_pools_and_why_facts_are_preserved_without_reapplying_modifiers();
projection.Missing_ambiguous_conditional_and_zero_perception_are_distinct();
projection.Weapon_selection_requires_current_supported_equipped_instance_evidence();
projection.Edition_and_source_failures_do_not_authorize_rolls();
projection.Live_melee_replay_recovers_from_zero_using_the_original_signed_pool();
Console.WriteLine("SR5 table dice: 7 tests passed (19 scoring cases, null/invalid faces, current read projection, unavailable cases and actual melee replay).");
