using PlateUpSeedTools.Engine.Data;

namespace PlateUpSeedTools.Engine.Cards;

public static partial class UnlockPackEvaluator
{
    /// <summary>
    /// Every card that could be offered on <paramref name="day"/> (null = on any day up to <paramref name="horizon"/>) by SOME
    /// seed and SOME sequence of picks - the search form's dropdown, which has no seed yet. Every offered card may be picked,
    /// except that a night with <paramref name="pinned"/> targets must take them when offered and drops the sequence if none
    /// were. <paramref name="optional"/> ("any day" targets) are never required.
    ///
    /// Owned sets are merged when nothing that decides eligibility differs (courses owned, guaranteed group owned, "blocks all
    /// other food" cards, and which of the cards relevant to the question are owned or blocked). Of the merged sets, one is kept
    /// for as long as it adds availability: some card it neither owns nor blocks that every set kept so far rules out. So no
    /// card is lost just because the first sets reached happened to own or block it. The walk first runs with only
    /// the targets as relevant cards; a card still unreached that has Requires gets its own walk with its prerequisite chain
    /// added.
    /// </summary>
    public static HashSet<int> GetReachableCardIds(
        GameDataRepository repo, IReadOnlyList<int> activePackIds, IReadOnlyList<int> bonusPackIds, IReadOnlySet<int> ownedIds,
        IReadOnlyList<(int Day, TargetMatcher Matcher)> pinned, IReadOnlyList<TargetMatcher> optional,
        int? day, int horizon, int tier)
    {
        var targetCards = pinned.Select(p => p.Matcher).Concat(optional).OfType<TargetMatcher.ExactCard>().Select(m => m.CardId).ToList();
        var reached = Walk(repo, activePackIds, ownedIds, pinned, day, horizon, tier, PrerequisiteClosure(repo, targetCards));

        var pool = new HashSet<int>();
        foreach (var packId in activePackIds.Concat(bonusPackIds))
        {
            CollectPool(repo, packId, pool);
        }

        // Unlockability, Requires and repeat-copy order are the reasons the first walk can miss a card that some picks would open
        // up. Only the prerequisites go into the second walk's state key: the card itself is covered by the keep rule.
        var tried = new HashSet<string>();
        while (true)
        {
            var waiting = pool.Where(id => !reached.Contains(id))
                .Select(repo.GetUnlock)
                .Where(u => u.IsUnlockable && (u.RequiresIds.Count > 0 || u.IsSpecificFranchiseTier))
                .Where(u => u.RequiresIds.All(r => reached.Contains(r) || ownedIds.Contains(r) || day is not null))
                .Select(u => PrerequisiteClosure(repo, [u.Id]).Where(id => id != u.Id).Order().ToList())
                .FirstOrDefault(required => required.Count > 0 && tried.Add(string.Join(',', required)));
            if (waiting is null)
            {
                break;
            }

            var relevant = PrerequisiteClosure(repo, targetCards);
            relevant.UnionWith(waiting);
            reached.UnionWith(Walk(repo, activePackIds, ownedIds, pinned, day, horizon, tier, relevant));
        }

        return reached;
    }

    private static HashSet<int> Walk(
        GameDataRepository repo, IReadOnlyList<int> activePackIds, IReadOnlySet<int> ownedIds,
        IReadOnlyList<(int Day, TargetMatcher Matcher)> pinned, int? day, int horizon, int tier, HashSet<int> relevant)
    {
        var lastDay = Math.Min(day ?? horizon, SeedSearcher.MaxTargetDay);
        var guaranteedGroups = GuaranteedGroups(repo, activePackIds);
        var offered = new HashSet<int>();
        var blocks = repo.AllUnlocksOrderedById
            .SelectMany(u => u.BlockedByIds.Select(blocker => (Blocker: blocker, Blocked: u.Id)))
            .ToLookup(p => p.Blocker, p => p.Blocked);
        var states = new List<(HashSet<int> Owned, List<TargetMatcher> Pending)> { (new HashSet<int>(ownedIds), []) };

        for (var night = 0; night <= lastDay && states.Count > 0; night++)
        {
            var request = new UnlockRequest(night, tier);
            var tonight = pinned.Where(p => p.Day == night).Select(p => p.Matcher).ToList();
            states = states.Select(s => (s.Owned, new List<TargetMatcher>(tonight))).ToList();

            foreach (var packId in activePackIds)
            {
                var next = new List<(HashSet<int> Owned, List<TargetMatcher> Pending)>();
                // Nothing follows the last popup of the last night, so its picks need not be worked out.
                var last = night == lastDay && packId == activePackIds[^1];

                // Per signature: the cards ruled out (owned or blocked) by EVERY set kept so far.
                var ruledOut = new Dictionary<string, List<int>>();
                void Keep(HashSet<int> owned, List<TargetMatcher> pending)
                {
                    bool RuledOut(int id) => owned.Contains(id) || (repo.TryGetUnlock(id, out var card) && card.BlockedByIds.Exists(owned.Contains));

                    var key = Signature(repo, owned, pending, relevant, guaranteedGroups);
                    if (!ruledOut.TryGetValue(key, out var stillExcluded))
                    {
                        ruledOut[key] = owned.Concat(owned.SelectMany(id => blocks[id])).Distinct().ToList();
                        next.Add((owned, pending));
                    }
                    else if (stillExcluded.RemoveAll(id => !RuledOut(id)) > 0)
                    {
                        next.Add((owned, pending));
                    }
                }

                foreach (var (owned, pending) in states)
                {
                    var offer = new HashSet<int>();
                    CollectPossibleCardIds(repo, packId, owned, request, offer);
                    if (offer.Count == 0)
                    {
                        Keep(owned, pending);
                        continue;
                    }

                    if (day is null || night == day)
                    {
                        offered.UnionWith(offer);
                    }

                    if (last)
                    {
                        continue;
                    }

                    var wanted = offer.Where(id => pending.Exists(m => m.Matches(repo.GetUnlock(id)))).ToList();
                    foreach (var id in wanted.Count > 0 ? wanted : offer.ToList())
                    {
                        var remaining = new List<TargetMatcher>(pending);
                        var index = remaining.FindIndex(m => m.Matches(repo.GetUnlock(id)));
                        if (index >= 0)
                        {
                            remaining.RemoveAt(index);
                        }

                        Keep([.. owned, id], remaining);
                    }
                }

                states = next;
            }

            states = states.Where(s => s.Pending.Count == 0).ToList();
        }

        return offered;
    }

    private static string Signature(
        GameDataRepository repo, HashSet<int> owned, List<TargetMatcher> pending, HashSet<int> relevant, HashSet<int> guaranteedGroups)
    {
        var phases = 0;
        var groups = 0;
        var blockers = new List<int>();
        foreach (var id in owned)
        {
            if (!repo.TryGetUnlock(id, out var card))
            {
                continue;
            }

            if (card.Kind == "Dish")
            {
                foreach (var phase in card.MenuPhases ?? [])
                {
                    phases |= 1 << phase;
                }
            }

            if (guaranteedGroups.Contains(card.UnlockGroup))
            {
                groups |= 1 << card.UnlockGroup;
            }

            if (card.BlocksAllOtherFood)
            {
                blockers.Add(id);
            }
        }

        var have = relevant.Where(owned.Contains).Order();
        var blocked = relevant.Where(id => repo.GetUnlock(id).BlockedByIds.Any(owned.Contains)).Order();
        return $"{phases}|{groups}|{string.Join(',', blockers.Order())}|{string.Join(',', have)}|{string.Join(',', blocked)}|{pending.Count}";
    }

    /// <summary>The given cards plus everything they require, directly or indirectly (and earlier copies of repeatable cards).</summary>
    private static HashSet<int> PrerequisiteClosure(GameDataRepository repo, IEnumerable<int> cardIds)
    {
        var result = new HashSet<int>();
        var queue = new Queue<int>(cardIds);
        while (queue.Count > 0)
        {
            var id = queue.Dequeue();
            if (!result.Add(id) || !repo.TryGetUnlock(id, out var card))
            {
                continue;
            }

            foreach (var required in card.RequiresIds)
            {
                queue.Enqueue(required);
            }

            if (card.IsSpecificFranchiseTier)
            {
                foreach (var sibling in UnlockNameResolver.GetRepeatableCardSiblings(repo, card).Where(s => s.MinimumFranchiseTier < card.MinimumFranchiseTier))
                {
                    queue.Enqueue(sibling.Id);
                }
            }
        }

        return result;
    }

    private static HashSet<int> GuaranteedGroups(GameDataRepository repo, IReadOnlyList<int> packIds)
    {
        var result = new HashSet<int>();
        void Visit(int packId)
        {
            var pack = repo.GetPack(packId);
            if (pack.Condition?.GuaranteedGroup is int group)
            {
                result.Add(group);
            }

            foreach (var sub in pack.SubPackIds ?? [])
            {
                Visit(sub);
            }
        }

        foreach (var packId in packIds)
        {
            Visit(packId);
        }

        return result;
    }

    /// <summary>Every card a pack (or its sub-packs) draws from at all, ignoring eligibility.</summary>
    private static void CollectPool(GameDataRepository repo, int packId, HashSet<int> pool)
    {
        var pack = repo.GetPack(packId);
        foreach (var sub in pack.SubPackIds ?? [])
        {
            CollectPool(repo, sub, pool);
        }

        if (pack.Selector is { } selector)
        {
            pool.UnionWith(CandidateSource(repo, pack, selector).Select(u => u.Id));
        }
    }
}
