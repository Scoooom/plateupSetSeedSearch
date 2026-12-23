namespace PlateUpSeedTools.Engine.Data;

/// <summary>
/// JSON shape for one entry in data/settings/cards/packs.json - a hand-curated (not generically
/// parsed) subset of the real UnlockPack graph, see CardExtractor.WritePacksFile's doc comment and
/// game-domain-knowledge.md's "Odin partial-field-read technique" note for why. Type is either
/// "composite" (KitchenData.CompositeUnlockPack, only SubPackIds set) or "modular"
/// (KitchenData.ModularUnlockPack, Selector/Condition/SorterPriority/Filter set).
/// </summary>
public sealed class UnlockPackData
{
    public required string Name { get; init; }

    public required string Type { get; init; }

    public List<int>? SubPackIds { get; init; }

    public SelectorData? Selector { get; init; }

    public ConditionData? Condition { get; init; }

    public SorterPriorityData? SorterPriority { get; init; }

    /// <summary>
    /// Port of UnlockSorterEncourageCard's per-pack config - a THIRD sorter (after Shuffle+Priority)
    /// that only "Autumn Dish Cards" and "January Cards" have, byte-verified from the raw Odin asset
    /// blob (Sorters: [Shuffle, Priority, EncourageCard] instead of the [Shuffle, Priority] pair
    /// every other currently-decoded pack has - see UnlockPackEvaluator's doc comment, which
    /// previously assumed that pair universally). Null for every other pack.
    /// </summary>
    public SorterEncourageCardData? SorterEncourageCard { get; init; }

    public FilterData? Filter { get; init; }

    /// <summary>
    /// Port of a ModularUnlockPack whose Sets is a UnlockSetFixed (a literal card list) rather than
    /// UnlockSetAutomatic (every Unlock). New in PlateUp 1.6 for "Theme Cards Pack" (Affordable/
    /// Charming/Exclusive/Formal only; byte-verified against the 1.6 asset, the 1.5 asset was
    /// Automatic). Null = Automatic (the default and every other pack). "forcedCard" selectors keep
    /// using SelectorData.FixedCardIds instead - this is for packs that still select normally
    /// (e.g. groupChoice) but only from a fixed pool.
    /// </summary>
    public List<int>? FixedCandidateIds { get; init; }

    /// <summary>
    /// Port of a ModularUnlockPack whose Sets list uses UnlockSetGroup / UnlockSetHalloween instead of
    /// UnlockSetAutomatic. The candidate pool is the CONCATENATION of each set's cards (not
    /// de-duplicated, like the original's AddRange), then ordered by ID. Null = Automatic.
    /// </summary>
    public List<CandidateSetData>? CandidateSets { get; init; }
}

/// <summary>"group" = UnlockSetGroup (every Unlock with UnlockGroup == Group); "halloween" = UnlockSetHalloween (UnlockGroup.Special with CardType.HalloweenTrick).</summary>
public sealed class CandidateSetData
{
    public required string Kind { get; init; }

    public int? Group { get; init; }
}

/// <summary>Port of UnlockSelectorGroupChoice/AnyFromGroup/MenuPhase/ForcedCard config - Kind picks which.</summary>
public sealed class SelectorData
{
    /// <summary>"groupChoice" | "anyFromGroup" | "menuPhase" | "forcedCard".</summary>
    public required string Kind { get; init; }

    public int? Group1 { get; init; }

    public int? Group2 { get; init; }

    public List<int>? Groups { get; init; }

    public int? Phase1 { get; init; }

    public int? Phase2 { get; init; }

    /// <summary>
    /// "forcedCard" only - the pack's Sets (KitchenData.UnlockSetFixed.Unlocks), a literal list of
    /// specific card IDs rather than a UnlockGroup-based candidate pool. Every other selector kind
    /// draws candidates from every Unlock (filtered by group membership at select time); this is the
    /// one case the port actually needs an explicit candidate SOURCE for - see
    /// UnlockPackEvaluator's doc comment on why Sets/IUnlockSet isn't modeled generically otherwise.
    /// </summary>
    public List<int>? FixedCardIds { get; init; }
}

/// <summary>Port of UnlockConditionRegular/Guarantee/Once config - Kind picks which.</summary>
public sealed class ConditionData
{
    /// <summary>"regular" | "guarantee" | "once".</summary>
    public required string Kind { get; init; }

    public int? DayInterval { get; init; }

    public int? DayOffset { get; init; }

    public int? DayMin { get; init; }

    public int? DayMax { get; init; }

    public int? TierRequired { get; init; }

    public int? MinDay { get; init; }

    public int? MinTier { get; init; }

    public int? GuaranteedGroup { get; init; }

    public int? Day { get; init; }
}

/// <summary>Port of UnlockSorterPriority's per-pack config.</summary>
public sealed class SorterPriorityData
{
    public required double Probability { get; init; }

    public required bool PrioritiseRequirements { get; init; }

    public required List<int> Groups { get; init; }

    public required List<int> DishTypes { get; init; }
}

/// <summary>
/// Port of UnlockSorterEncourageCard's per-pack config. Both known instances (Autumn Dish Cards,
/// January Cards - the two packs whose Filter has AllowBaseDishes=true, i.e. the "which of this
/// setting's dish choices did you NOT pick" packs) reference the OTHER dish option(s) the player
/// didn't choose - e.g. Autumn Dish Cards' CardIds is [Turkey Base, Nut Roast Base]. Every night
/// this sorter runs, it draws one RNG value ("shuffle-then-discard" fidelity, same as Priority -
/// runs even on nights the pack's Condition ultimately declines) and, if the roll succeeds, pushes
/// any candidate in CardIds to the very end of the (already Shuffle+Priority-sorted) list. Since the
/// unchosen base dish legitimately remains a candidate (AllowBaseDishes=true, not yet owned), this
/// can change which 2 candidates a Group1==Group2 selector lands on even though CardIds itself is
/// never one of the offered 2 - a real, ground-truth-found bug where the port's assumed universal
/// [Shuffle, Priority] pair silently desynced the RNG-to-candidate mapping for these two packs
/// specifically. See CardDrawSimulatorGroundTruthTests.MatchesRealAutumnFranchiseDayNineCapture.
/// </summary>
public sealed class SorterEncourageCardData
{
    public required double Probability { get; init; }

    public required List<int> CardIds { get; init; }
}

/// <summary>Port of FilterBasic's Ignore*/Allow* flags.</summary>
public sealed class FilterData
{
    public required bool IgnoreUnlockability { get; init; }

    public required bool IgnoreFranchiseTier { get; init; }

    public required bool IgnoreDuplicateFilter { get; init; }

    public required bool IgnoreRequirements { get; init; }

    public required bool AllowBaseDishes { get; init; }

    public required bool IgnoreBlocksOtherFood { get; init; }

    public required bool IgnoreFilterByHasMain { get; init; }

    /// <summary>
    /// True: an IsSpecificFranchiseTier candidate (a repeatable franchise-carryover card, e.g.
    /// "Variety" - one record per time it's been taken across separate franchise cycles) is
    /// eligible based on cumulative same-name ownership only (owns every earlier copy), never on the
    /// declared tier - default false (unset) so every pack deserialized from packs.json keeps the
    /// original exact-tier-match rule, which is real and ground-truth-verified for the ACTUAL
    /// simulated card draw (changing it there was tried and measurably broke a real captured 16-day
    /// sequence - which candidates are even IN the pool affects the RNG shuffle for every other
    /// candidate offered that same night, not just repeatable cards). Not `required` for exactly that
    /// reason: adding a required field would break deserializing every existing pack's Filter blob.
    /// Set true by UnlockPackEvaluator's CarryoverFilter (hand-constructed, not JSON - carryover
    /// validation is a self-report, never a simulated draw) and by the day-target/"possible cards"
    /// dropdown's reachability query (a UI convenience preview, also never a simulated draw - see
    /// GetPossibleCardIds's doc comment) - NOT by anything feeding the real GetModularOptions draw
    /// path, which must keep the exact-match rule to stay ground-truth-correct.
    /// </summary>
    public bool TreatSpecificFranchiseTierAsCumulativeCopy { get; init; }

    /// <summary>
    /// Port of KitchenData.FilterByDish (new in PlateUp 1.6) with AllowIfOnList=true, which every
    /// currently-known user (Upton Abbey's "Upton Cards - Mains"/"- Sides") sets. Null (the default,
    /// and every pre-1.6 pack) = no such filter. Non-null = block every candidate that is NOT a Dish
    /// whose DishType is in this list (FilterByDish blocks all non-Dish unlocks outright). A pack
    /// that ever uses AllowIfOnList=false would need an explicit flag here - none does yet.
    /// Optional (not `required`) so every existing packs.json Filter blob keeps deserializing.
    /// </summary>
    public List<int>? AllowedDishTypes { get; init; }

    /// <summary>
    /// Port of the Autumn Rush mod's MissingCourseFilter: day -> MenuPhase. On a listed day, if no owned
    /// Dish provides that phase, every candidate that is not a Dish providing it is blocked. If an owned
    /// Dish already provides it, and on unlisted days, nothing is blocked. Null (every other pack) = no
    /// such filter.
    /// </summary>
    public Dictionary<int, int>? RequiredPhaseByDay { get; init; }
}
