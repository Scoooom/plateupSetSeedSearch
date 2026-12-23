using PlateUpSeedTools.Engine.Data;

namespace PlateUpSeedTools.Engine.Cards;

public static partial class UnlockPackEvaluator
{
    /// <summary>
    /// Every card that could be offered on <paramref name="day"/> (null = on any day up to <paramref name="horizon"/>) by some
    /// seed and some sequence of picks - the search form's dropdown, which has no seed yet.
    ///
    /// No picks are tried. One pass over the nights keeps two sets: what COULD be owned (the starting cards, the listed targets
    /// and everything an earlier night could offer) and what is CERTAINLY owned (the starting cards and listed targets, plus a
    /// theme once its guaranteed night has passed). Things a card needs (Requires, a main, a course) are checked against the
    /// first; things that rule it out (already owned, BlockedBy, "blocks all other food") against the second. So a card a run
    /// can deliver is never left out, but one can be listed that no run delivers, e.g. needing two earlier picks when there
    /// were not nights enough for both.
    /// </summary>
    public static HashSet<int> GetReachableCardIds(
        GameDataRepository repo, IReadOnlyList<int> activePackIds, IReadOnlySet<int> ownedIds,
        IReadOnlyList<(int Day, int CardId)> listed, int? day, int horizon, int tier)
    {
        var lastDay = Math.Min(day ?? horizon, SeedSearcher.MaxTargetDay);
        var could = new HashSet<int>(ownedIds);
        var certain = new HashSet<int>(ownedIds);
        var heldGroups = new HashSet<int>();
        var result = new HashSet<int>();

        for (var night = 0; night <= lastDay; night++)
        {
            var request = new UnlockRequest(night, tier);
            foreach (var packId in activePackIds)
            {
                var offer = new HashSet<int>();
                var firing = FirstFiringPack(repo, packId, could, certain, heldGroups, request, offer);
                if (firing is null)
                {
                    continue;
                }

                if (day is null || night == day)
                {
                    result.UnionWith(offer);
                }

                // A guaranteed card (the theme) has to be picked, so from here on one of its group is owned.
                if (firing.Condition!.GuaranteedGroup is int group)
                {
                    heldGroups.Add(group);
                }

                could.UnionWith(offer);
            }

            foreach (var (listedDay, cardId) in listed)
            {
                if (listedDay == night)
                {
                    could.Add(cardId);
                    certain.Add(cardId);
                }
            }
        }

        return result;
    }

    /// <summary>The first sub-pack (or the pack itself) that offers something tonight, with everything it could offer.</summary>
    private static UnlockPackData? FirstFiringPack(
        GameDataRepository repo, int packId, HashSet<int> could, HashSet<int> certain, HashSet<int> heldGroups,
        UnlockRequest request, HashSet<int> offer)
    {
        var pack = repo.GetPack(packId);
        if (pack.Type == "composite")
        {
            foreach (var subPackId in pack.SubPackIds ?? [])
            {
                if (FirstFiringPack(repo, subPackId, could, certain, heldGroups, request, offer) is { } firing)
                {
                    return firing;
                }
            }

            return null;
        }

        var condition = pack.Condition ?? throw new InvalidOperationException($"Modular pack '{pack.Name}' has no Condition");
        if (!ShouldProvide(repo, condition, certain, request)
            || (condition.GuaranteedGroup is int group && heldGroups.Contains(group)))
        {
            return null;
        }

        var filter = AsCumulativeCopyFilter(pack.Filter ?? throw new InvalidOperationException($"Modular pack '{pack.Name}' has no Filter"));
        var selector = pack.Selector ?? throw new InvalidOperationException($"Modular pack '{pack.Name}' has no Selector");
        var candidates = CandidateSource(repo, pack, selector)
            .Where(c => !ShouldBlockCard(repo, c, could, request, filter, certain))
            .ToList();
        if (SelectOptions(selector, candidates, skipChoices: 0).Unlock1Id is null)
        {
            return null;
        }

        offer.UnionWith(GetReachableIds(selector, candidates));
        return pack;
    }
}
