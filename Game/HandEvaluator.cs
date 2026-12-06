namespace Poker.Game;

public enum HandCategory
{
    HighCard,
    Pair,
    TwoPair,
    ThreeOfAKind,
    Straight,
    Flush,
    FullHouse,
    FourOfAKind,
    StraightFlush
}

public sealed record HandValue(HandCategory Category, IReadOnlyList<int> TieBreakers) : IComparable<HandValue>
{
    public int CompareTo(HandValue? other)
    {
        if (other is null)
        {
            return 1;
        }

        var categoryComparison = Category.CompareTo(other.Category);
        if (categoryComparison != 0)
        {
            return categoryComparison;
        }

        for (var index = 0; index < Math.Min(TieBreakers.Count, other.TieBreakers.Count); index++)
        {
            var comparison = TieBreakers[index].CompareTo(other.TieBreakers[index]);
            if (comparison != 0)
            {
                return comparison;
            }
        }

        return TieBreakers.Count.CompareTo(other.TieBreakers.Count);
    }
}

public static class HandEvaluator
{
    public static HandValue BestOf(IEnumerable<Card> cards)
    {
        var allCards = cards.ToArray();
        if (allCards.Length < 5)
        {
            throw new ArgumentException("At least five cards are required to evaluate a hand.", nameof(cards));
        }

        HandValue? best = null;
        foreach (var combination in Combinations(allCards, 5))
        {
            var value = EvaluateFive(combination);
            if (best is null || value.CompareTo(best) > 0)
            {
                best = value;
            }
        }

        return best!;
    }

    private static HandValue EvaluateFive(IReadOnlyCollection<Card> cards)
    {
        var ranks = cards.Select(card => (int)card.Rank).OrderDescending().ToArray();
        var groups = cards.GroupBy(card => (int)card.Rank)
            .Select(group => (Rank: group.Key, Count: group.Count()))
            .OrderByDescending(group => group.Count)
            .ThenByDescending(group => group.Rank)
            .ToArray();
        var flush = cards.Select(card => card.Suit).Distinct().Count() == 1;
        var straightHigh = StraightHigh(ranks);

        if (flush && straightHigh > 0)
        {
            return new HandValue(HandCategory.StraightFlush, [straightHigh]);
        }

        if (groups[0].Count == 4)
        {
            return new HandValue(HandCategory.FourOfAKind, [groups[0].Rank, groups[1].Rank]);
        }

        if (groups[0].Count == 3 && groups[1].Count == 2)
        {
            return new HandValue(HandCategory.FullHouse, [groups[0].Rank, groups[1].Rank]);
        }

        if (flush)
        {
            return new HandValue(HandCategory.Flush, ranks);
        }

        if (straightHigh > 0)
        {
            return new HandValue(HandCategory.Straight, [straightHigh]);
        }

        if (groups[0].Count == 3)
        {
            return new HandValue(HandCategory.ThreeOfAKind,
                [groups[0].Rank, .. groups.Skip(1).Select(group => group.Rank).OrderDescending()]);
        }

        if (groups[0].Count == 2 && groups[1].Count == 2)
        {
            var pairs = groups.Where(group => group.Count == 2).Select(group => group.Rank).OrderDescending();
            return new HandValue(HandCategory.TwoPair, [.. pairs, groups.First(group => group.Count == 1).Rank]);
        }

        if (groups[0].Count == 2)
        {
            return new HandValue(HandCategory.Pair,
                [groups[0].Rank, .. groups.Skip(1).Select(group => group.Rank).OrderDescending()]);
        }

        return new HandValue(HandCategory.HighCard, ranks);
    }

    private static int StraightHigh(IEnumerable<int> descendingRanks)
    {
        var ranks = descendingRanks.Distinct().OrderDescending().ToArray();
        if (ranks.Length != 5)
        {
            return 0;
        }

        if (ranks[0] - ranks[4] == 4)
        {
            return ranks[0];
        }

        return ranks.SequenceEqual([14, 5, 4, 3, 2]) ? 5 : 0;
    }

    private static IEnumerable<Card[]> Combinations(Card[] cards, int count)
    {
        var indices = Enumerable.Range(0, count).ToArray();
        while (true)
        {
            yield return indices.Select(index => cards[index]).ToArray();
            var position = count - 1;
            while (position >= 0 && indices[position] == cards.Length - count + position)
            {
                position--;
            }

            if (position < 0)
            {
                yield break;
            }

            indices[position]++;
            for (var next = position + 1; next < count; next++)
            {
                indices[next] = indices[next - 1] + 1;
            }
        }
    }
}
