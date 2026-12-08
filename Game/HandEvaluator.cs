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

    public static string? DescribeBest(IEnumerable<Card> cards)
    {
        var allCards = cards.ToArray();
        if (allCards.Length == 0)
        {
            return null;
        }

        var value = allCards.Length >= 5 ? BestOf(allCards) : EvaluateIncomplete(allCards);
        return value.Category switch
        {
            HandCategory.HighCard => $"{RankName(value.TieBreakers[0])} high",
            HandCategory.Pair => $"Pair of {RankPlural(value.TieBreakers[0])}",
            HandCategory.TwoPair => $"Two pair, {RankPlural(value.TieBreakers[0])} and {RankPlural(value.TieBreakers[1])}",
            HandCategory.ThreeOfAKind => $"Three of a kind, {RankPlural(value.TieBreakers[0])}",
            HandCategory.Straight => $"{RankName(value.TieBreakers[0])}-high straight",
            HandCategory.Flush => $"{RankName(value.TieBreakers[0])}-high flush",
            HandCategory.FullHouse => $"Full house, {RankPlural(value.TieBreakers[0])} over {RankPlural(value.TieBreakers[1])}",
            HandCategory.FourOfAKind => $"Four of a kind, {RankPlural(value.TieBreakers[0])}",
            HandCategory.StraightFlush => $"{RankName(value.TieBreakers[0])}-high straight flush",
            _ => throw new ArgumentOutOfRangeException(nameof(cards))
        };
    }

    private static HandValue EvaluateIncomplete(IReadOnlyCollection<Card> cards)
    {
        var groups = cards.GroupBy(card => (int)card.Rank)
            .Select(group => (Rank: group.Key, Count: group.Count()))
            .OrderByDescending(group => group.Count)
            .ThenByDescending(group => group.Rank)
            .ToArray();

        if (groups[0].Count == 4)
        {
            return new HandValue(HandCategory.FourOfAKind, [groups[0].Rank]);
        }

        if (groups[0].Count == 3)
        {
            return new HandValue(HandCategory.ThreeOfAKind, [groups[0].Rank]);
        }

        var pairs = groups.Where(group => group.Count == 2).Select(group => group.Rank).OrderDescending().ToArray();
        if (pairs.Length >= 2)
        {
            return new HandValue(HandCategory.TwoPair, pairs);
        }

        if (pairs.Length == 1)
        {
            return new HandValue(HandCategory.Pair, [pairs[0]]);
        }

        return new HandValue(HandCategory.HighCard, [groups[0].Rank]);
    }

    private static string RankName(int rank) => ((Rank)rank) switch
    {
        Rank.Two => "Two",
        Rank.Three => "Three",
        Rank.Four => "Four",
        Rank.Five => "Five",
        Rank.Six => "Six",
        Rank.Seven => "Seven",
        Rank.Eight => "Eight",
        Rank.Nine => "Nine",
        Rank.Ten => "Ten",
        Rank.Jack => "Jack",
        Rank.Queen => "Queen",
        Rank.King => "King",
        Rank.Ace => "Ace",
        _ => throw new ArgumentOutOfRangeException(nameof(rank))
    };

    private static string RankPlural(int rank) => ((Rank)rank) switch
    {
        Rank.Two => "Twos",
        Rank.Three => "Threes",
        Rank.Four => "Fours",
        Rank.Five => "Fives",
        Rank.Six => "Sixes",
        Rank.Seven => "Sevens",
        Rank.Eight => "Eights",
        Rank.Nine => "Nines",
        Rank.Ten => "Tens",
        Rank.Jack => "Jacks",
        Rank.Queen => "Queens",
        Rank.King => "Kings",
        Rank.Ace => "Aces",
        _ => throw new ArgumentOutOfRangeException(nameof(rank))
    };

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
