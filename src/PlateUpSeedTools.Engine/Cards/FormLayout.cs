using System.Numerics;
using PlateUpSeedTools.Engine.Data;

namespace PlateUpSeedTools.Engine.Cards;

/// <summary>
/// Can the search form's rows be laid out on the popups of a run? Each row takes one popup that offers it (on its day, or any
/// for an "any day" row), and everything a card Requires has to be owned from the start or picked on an earlier popup -
/// by another row, or on a popup no row took. An "Any ..." row takes a popup but satisfies no requirement.
///
/// So every card of a row, and every card those require, needs a popup of its own, with requirements first (and a card
/// that is BlockedBy another one before that one). Without such orderings this is a plain matching of cards to popups;
/// only the cards that have to be ordered are tried popup by popup.
/// </summary>
internal sealed class FormLayout
{
    private readonly GameDataRepository _repo;
    private readonly IReadOnlyList<(int Night, HashSet<int> Offer)> _popups; // in the order they are shown, at most 64
    private readonly IReadOnlySet<int> _ownedAtStart;
    private readonly Dictionary<int, ulong> _offeredAt = new(); // card -> the popups that offer it

    public FormLayout(GameDataRepository repo, IReadOnlyList<(int Night, HashSet<int> Offer)> popups, IReadOnlySet<int> ownedAtStart)
    {
        if (popups.Count > 64)
        {
            throw new ArgumentException("More popups than fit in the masks.", nameof(popups));
        }

        _repo = repo;
        _popups = popups;
        _ownedAtStart = ownedAtStart;
        for (var i = 0; i < popups.Count; i++)
        {
            foreach (var card in popups[i].Offer)
            {
                _offeredAt[card] = _offeredAt.GetValueOrDefault(card) | (1UL << i);
            }
        }
    }

    /// <summary>A row with a null Matcher only takes up a popup, whatever it offers.</summary>
    public bool Fits(IReadOnlyList<(int? Day, TargetMatcher? Matcher)> rows)
    {
        var domains = new List<ulong>(); // per thing that needs a popup, the popups it could take
        var itemOfCard = new Dictionary<int, int>();
        foreach (var (day, matcher) in rows)
        {
            var night = day is int d ? NightMask(d) : ulong.MaxValue;
            if (matcher is TargetMatcher.ExactCard exact)
            {
                if (_ownedAtStart.Contains(exact.CardId) || !itemOfCard.TryAdd(exact.CardId, domains.Count))
                {
                    return false; // cannot be picked (again)
                }

                domains.Add(_offeredAt.GetValueOrDefault(exact.CardId) & night);
            }
            else
            {
                var mask = 0UL;
                for (var i = 0; i < _popups.Count; i++)
                {
                    if (_popups[i].Offer.Any(id => matcher?.Matches(_repo.GetUnlock(id)) ?? true))
                    {
                        mask |= 1UL << i;
                    }
                }

                domains.Add(mask & night);
            }
        }

        // What the rows' cards require and no row supplies needs a popup too.
        var before = new List<(int Earlier, int Later)>();
        var queue = new Queue<int>(itemOfCard.Keys);
        while (queue.Count > 0)
        {
            var card = queue.Dequeue();
            foreach (var required in RequirementsOf(card))
            {
                if (_ownedAtStart.Contains(required))
                {
                    continue;
                }

                if (!itemOfCard.TryGetValue(required, out var item))
                {
                    item = domains.Count;
                    itemOfCard.Add(required, item);
                    domains.Add(_offeredAt.GetValueOrDefault(required));
                    queue.Enqueue(required);
                }

                before.Add((item, itemOfCard[card]));
            }
        }

        foreach (var (card, item) in itemOfCard)
        {
            foreach (var blocker in _repo.GetUnlock(card).BlockedByIds)
            {
                if (_ownedAtStart.Contains(blocker))
                {
                    return false;
                }

                if (blocker != card && itemOfCard.TryGetValue(blocker, out var other))
                {
                    before.Add((item, other));
                }
            }
        }

        return Solve([.. domains], before);
    }

    private bool Solve(ulong[] domains, List<(int Earlier, int Later)> before)
    {
        // Narrow every ordered pair until nothing changes.
        for (var changed = true; changed;)
        {
            changed = false;
            foreach (var (earlier, later) in before)
            {
                if (domains[earlier] == 0 || domains[later] == 0)
                {
                    return false;
                }

                var first = BitOperations.TrailingZeroCount(domains[earlier]);
                var last = BitOperations.Log2(domains[later]);
                var narrowedLater = domains[later] & (first >= 63 ? 0UL : ulong.MaxValue << (first + 1));
                var narrowedEarlier = domains[earlier] & ((1UL << last) - 1);
                changed |= narrowedLater != domains[later] || narrowedEarlier != domains[earlier];
                domains[later] = narrowedLater;
                domains[earlier] = narrowedEarlier;
            }
        }

        if (!EachCanHaveItsOwnPopup(domains))
        {
            return false;
        }

        // Fix the popup of the most constrained card that is still open and has an order to keep.
        var branch = -1;
        foreach (var (earlier, later) in before)
        {
            foreach (var item in (ReadOnlySpan<int>)[earlier, later])
            {
                if (BitOperations.PopCount(domains[item]) > 1
                    && (branch < 0 || BitOperations.PopCount(domains[item]) < BitOperations.PopCount(domains[branch])))
                {
                    branch = item;
                }
            }
        }

        if (branch < 0)
        {
            return true; // every ordered card sits on one popup, and the matching above covers the rest
        }

        for (var options = domains[branch]; options != 0; options &= options - 1)
        {
            var popup = options & (~options + 1);
            var next = new ulong[domains.Length];
            for (var i = 0; i < domains.Length; i++)
            {
                next[i] = i == branch ? popup : domains[i] & ~popup;
            }

            if (Solve(next, before))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Bipartite matching (augmenting paths).</summary>
    private static bool EachCanHaveItsOwnPopup(ulong[] domains)
    {
        Span<int> holder = stackalloc int[64];
        holder.Fill(-1);
        for (var item = 0; item < domains.Length; item++)
        {
            var visited = 0UL;
            if (!Place(item, ref visited, holder))
            {
                return false;
            }
        }

        return true;

        bool Place(int item, ref ulong visited, Span<int> holder)
        {
            for (var options = domains[item] & ~visited; options != 0; options = domains[item] & ~visited)
            {
                var popup = BitOperations.TrailingZeroCount(options);
                visited |= 1UL << popup;
                if (holder[popup] < 0 || Place(holder[popup], ref visited, holder))
                {
                    holder[popup] = item;
                    return true;
                }
            }

            return false;
        }
    }

    private ulong NightMask(int night)
    {
        var mask = 0UL;
        for (var i = 0; i < _popups.Count; i++)
        {
            if (_popups[i].Night == night)
            {
                mask |= 1UL << i;
            }
        }

        return mask;
    }

    /// <summary>A card's Requires, plus the earlier copies of a repeatable card.</summary>
    private IEnumerable<int> RequirementsOf(int cardId)
    {
        var card = _repo.GetUnlock(cardId);
        return card.IsSpecificFranchiseTier
            ? card.RequiresIds.Concat(UnlockNameResolver.GetRepeatableCardSiblings(_repo, card)
                .Where(s => s.MinimumFranchiseTier < card.MinimumFranchiseTier).Select(s => s.Id))
            : card.RequiresIds;
    }
}
