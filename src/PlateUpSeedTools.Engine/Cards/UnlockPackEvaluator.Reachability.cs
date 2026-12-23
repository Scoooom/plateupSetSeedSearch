using PlateUpSeedTools.Engine.Data;

namespace PlateUpSeedTools.Engine.Cards;

public static partial class UnlockPackEvaluator
{
    /// <summary>
    /// Every card that could be offered on <paramref name="day"/> (null = on any day up to <paramref name="horizon"/>) by some
    /// seed and some sequence of picks - the search form's dropdown, which has no seed yet.
    ///
    /// A card is listed only if the whole form, with that card added on that day, can be laid out: every row on its own popup,
    /// and everything a card Requires either owned from the start or picked on an earlier popup (another row, or a night no
    /// row has claimed). See <see cref="FormLayout"/>. <paramref name="rows"/> are the OTHER rows of the form (Day null = "any
    /// day"). A dated row that cannot be laid out with the rows before it still takes up a popup on its day, but its card is
    /// not looked at further, so that one impossible row does not empty every other row's list. Rules other than Requires (a course, "needs a main") do not claim nights.
    ///
    /// Which cards each night can offer comes first, and there no picks are tried. One pass over the nights keeps two sets: what COULD be owned (the starting cards, the listed targets
    /// and everything an earlier night could offer) and what is CERTAINLY owned (the starting cards and listed targets, plus a
    /// theme once its guaranteed night has passed). Things a card needs (Requires, a main, a course) are checked against the
    /// first; things that rule it out (already owned, BlockedBy, "blocks all other food") against the second. So a card a run
    /// can deliver is never left out, but one can be listed that no run delivers, e.g. needing two earlier picks when there
    /// were not nights enough for both.
    /// </summary>
    public static HashSet<int> GetReachableCardIds(
        GameDataRepository repo, IReadOnlyList<int> activePackIds, IReadOnlySet<int> ownedIds,
        IReadOnlyList<(int? Day, TargetMatcher Matcher)> rows, int? day, int horizon, int tier)
    {
        // The offers go to the horizon whatever day is asked: rows on later days have requirements too.
        var lastDay = Math.Min(Math.Max(day ?? horizon, horizon), SeedSearcher.MaxTargetDay);
        var could = new HashSet<int>(ownedIds);
        var certain = new HashSet<int>(ownedIds);
        var heldGroups = new HashSet<int>();
        var popups = new List<(int Night, HashSet<int> Offer)>();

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

                popups.Add((night, offer));

                // A guaranteed card (the theme) has to be picked, so from here on one of its group is owned.
                if (firing.Condition!.GuaranteedGroup is int group)
                {
                    heldGroups.Add(group);
                }

                could.UnionWith(offer);
            }

            foreach (var (rowDay, matcher) in rows)
            {
                if (rowDay == night && matcher is TargetMatcher.ExactCard exact)
                {
                    could.Add(exact.CardId);
                    certain.Add(exact.CardId);
                }
            }
        }

        var layout = new FormLayout(repo, popups, ownedIds);
        var kept = new List<(int? Day, TargetMatcher? Matcher)>();
        foreach (var row in rows.OrderBy(r => r.Day ?? int.MaxValue))
        {
            if (layout.Fits([.. kept, row]))
            {
                kept.Add(row);
            }
            else if (row.Day is not null && layout.Fits([.. kept, (row.Day, null)]))
            {
                kept.Add((row.Day, null));
            }
        }

        return popups.Where(p => day is null || p.Night == day)
            .SelectMany(p => p.Offer)
            .Distinct()
            .Where(id => layout.Fits([.. kept, (day, new TargetMatcher.ExactCard(id))]))
            .ToHashSet();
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
