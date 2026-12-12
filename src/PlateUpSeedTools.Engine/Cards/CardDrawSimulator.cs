using PlateUpSeedTools.Engine.Data;
using PlateUpSeedTools.Engine.Seeding;

namespace PlateUpSeedTools.Engine.Cards;

/// <summary>
/// One night's simulated card offer. Unlock1Id/Unlock2Id are null if nothing was offered that night.
/// SourcePackId is the AssetReference ID of whichever pack in the active-pack try-order actually
/// produced the offer (see data/settings/cards/packs.json) - null when nothing was offered.
/// </summary>
public sealed record CardDayResult(
    int Day, int? Unlock1Id, int? Unlock2Id, int? SelectedId, int? SourcePackId = null,
    // 0 for the night's first offer popup. A night can show more than one popup (see CardDrawSimulator.SimulateNight): each
    // active pack that offers something is its own popup, shown one after the other.
    int PopupIndex = 0,
    // Popups 1+ of the same night (empty on the usual single-popup night). Only set on the PopupIndex 0 result.
    IReadOnlyList<CardDayResult>? LaterPopups = null);

/// <summary>
/// Port of RestaurantMode/Kitchen/FindBonusUnlocks.cs's per-night card-draw logic - see
/// game-domain-knowledge.md's "Card draw RNG" section for the full mechanics. Assumes
/// Pref.SeedsAffectEverything is true (the default) - see that section's point 4.
///
/// More than one active pack can offer a card the same night (Turbo and Upton Abbey with heat 2+, nights 1-2
/// - ground-truth sweep CardHeatFranchiseSweep_1_6). The real game shows each pack's offer as its own popup, one
/// after the other (FindBonusUnlocks), so a night is a list of popups: see <see cref="SimulateNight"/>. Popup
/// ORDER is heat bonus packs first (in the order their cards were granted), then the setting's own pack -
/// captured from a real Turbo / heat 10 run (see the constructor).
/// </summary>
public sealed class CardDrawSimulator
{
    private const int CardDrawCategorySeed = 84902921;

    private readonly GameDataRepository _repo;
    private readonly Seed _seed;
    private readonly List<int> _activePackIds;
    private readonly HashSet<int> _ownedIds;
    private readonly int _tier;

    public CardDrawSimulator(GameDataRepository repo, Seed seed, int settingPackId, ResolvedRunSetup setup, int tier = 0)
    {
        _repo = repo;
        _seed = seed;
        // Popup order: the heat bonus packs (in the order their cards were granted), THEN the setting's own pack. Ground truth: a real
        // Turbo / Pies / heat 10 / "cuddle" run (Player.log 2026-12-12) showed Heat 2's pack, Heat 10's pack, then Turbo's pack on nights
        // 1 and 2 - the player saw the heat cards first, then the setting's. (A restaurant-free sweep assumed the reverse.)
        _activePackIds = [.. setup.BonusPackIds, settingPackId];
        _ownedIds = new HashSet<int>(setup.InitiallyOwnedIds);
        _tier = tier;
    }

    /// <summary>
    /// Simulates one night. <paramref name="selectPolicy"/> decides which of the (up to two) offered
    /// cards the simulated player accepts - the accepted card is added to the owned set and affects
    /// every subsequent night's filtering (dedup/Requires/BlockedBy/BlocksAllOtherFood - see
    /// game-domain-knowledge.md point 6, "current_cards = only accepted unlocks"). Pass a policy that
    /// returns null to simulate declining (no trace left, matching the real game).
    /// Days must be simulated in increasing order (each night's owned-set mutation feeds the next).
    /// <paramref name="skipChoices"/> models a Bay Leaves reroll (candidates[skipChoices %
    /// candidates.Count] - a deterministic re-index into the same pre-shuffled pool, not fresh RNG,
    /// see UnlockSelector.GetOffsetChoice) - defaults to 0, the normal non-rerolled offer.
    /// Returns the night's FIRST popup; if the night has more, they are in <see cref="CardDayResult.LaterPopups"/>
    /// and the same policy is applied to each (use <see cref="SimulateNight"/> to tell them apart).
    /// </summary>
    public CardDayResult SimulateDay(int day, Func<UnlockOptions, int?> selectPolicy, int skipChoices = 0) =>
        SimulateNight(day, (_, offered) => selectPolicy(offered), skipChoices);

    /// <summary>
    /// Simulates one whole night as an ordered list of popups: every active pack in turn (setting pack, then bonus
    /// packs) that has an offer becomes one popup, and the pick for each is added to the owned set BEFORE the next
    /// pack is evaluated (the game shows them one at a time). <paramref name="selectPolicy"/> receives the popup's
    /// 0-based ordinal and its options. <paramref name="skipChoices"/> (reroll) applies to the first popup only.
    /// A night with no offer returns a single empty result. Every popup of the night is always evaluated, so
    /// the policy sees them all even if an earlier popup was declined.
    /// </summary>
    public CardDayResult SimulateNight(int day, Func<int, UnlockOptions, int?> selectPolicy, int skipChoices = 0)
    {
        var request = new UnlockRequest(day, _tier);
        var popups = new List<CardDayResult>();
        foreach (var packId in _activePackIds)
        {
            // Fresh UnityRandom per pack try - the real game reseeds fresh per top-level pack entity
            // (each popup is its own FindBonusUnlocks update with a new FixedSeedContext).
            var rng = new FixedSeedContext(_seed, unchecked(CardDrawCategorySeed * 1231231 + day)).UseSubcontext(1).CreateRandom();
            var (options, sourcePackId) = UnlockPackEvaluator.GetOptionsWithSource(
                _repo, packId, _ownedIds, request, rng, popups.Count == 0 ? skipChoices : 0);
            if (options.Unlock1Id is null)
            {
                continue;
            }

            var selectedId = selectPolicy(popups.Count, options);
            if (selectedId is int id)
            {
                _ownedIds.Add(id);
            }

            popups.Add(new CardDayResult(day, options.Unlock1Id, options.Unlock2Id, selectedId, sourcePackId, popups.Count));
        }

        if (popups.Count == 0)
        {
            return new CardDayResult(day, null, null, null);
        }

        return popups.Count == 1 ? popups[0] : popups[0] with { LaterPopups = popups.Skip(1).ToList() };
    }

    /// <summary>The first popup followed by any later ones - convenience for callers that loop over a night.</summary>
    public static IEnumerable<CardDayResult> Popups(CardDayResult night)
    {
        yield return night;
        foreach (var later in night.LaterPopups ?? [])
        {
            yield return later;
        }
    }

    /// <summary>A copy of the current owned set (for callers that need to plan a night from the simulator's present state).</summary>
    public HashSet<int> OwnedSnapshot() => new(_ownedIds);

    /// <summary>How many packs are active (setting pack + bonus packs): the most popups a night can have.</summary>
    public int ActivePackCount => _activePackIds.Count;

    /// <summary>
    /// Read-only peek at what a given night's offer would be - never mutates the owned set, never
    /// commits a pick. Used by search to probe "would a reroll (skipChoices: 1) land a wanted card
    /// this night" without disturbing the real day-by-day simulation.
    /// </summary>
    public (UnlockOptions Options, int? SourcePackId) PeekOffer(int day, int skipChoices = 0) =>
        ComputeOffer(day, skipChoices);

    /// <summary>
    /// Read-only: the next popup at or after active pack <paramref name="firstPackIndex"/> against the CURRENT owned set (callers
    /// that walk a night popup by popup build a simulator per step with the owned set after the earlier picks). Null when no
    /// remaining pack offers anything. PackIndex is the pack that produced it - pass PackIndex + 1 for the following popup.
    /// </summary>
    public (UnlockOptions Options, int? SourcePackId, int PackIndex)? PeekPopup(int day, int firstPackIndex, int skipChoices = 0)
    {
        var request = new UnlockRequest(day, _tier);
        for (var i = firstPackIndex; i < _activePackIds.Count; i++)
        {
            var rng = new FixedSeedContext(_seed, unchecked(CardDrawCategorySeed * 1231231 + day)).UseSubcontext(1).CreateRandom();
            var (options, sourcePackId) = UnlockPackEvaluator.GetOptionsWithSource(_repo, _activePackIds[i], _ownedIds, request, rng, skipChoices);
            if (options.Unlock1Id is not null)
            {
                return (options, sourcePackId, i);
            }
        }

        return null;
    }

    private (UnlockOptions Options, int? SourcePackId) ComputeOffer(int day, int skipChoices)
    {
        var request = new UnlockRequest(day, _tier);

        foreach (var packId in _activePackIds)
        {
            // Fresh UnityRandom per pack try - the real game reseeds fresh per top-level pack entity
            // via FixedSeedContext(seed, 84902921*1231231+day).UseSubcontext(1), not once per night;
            // see game-domain-knowledge.md point 4-5 for why trying multiple packs is RNG-safe.
            var rng = new FixedSeedContext(_seed, unchecked(CardDrawCategorySeed * 1231231 + day)).UseSubcontext(1).CreateRandom();
            var result = UnlockPackEvaluator.GetOptionsWithSource(_repo, packId, _ownedIds, request, rng, skipChoices);
            if (result.Options.Unlock1Id is not null)
            {
                return result;
            }
        }

        return (default, null);
    }
}
