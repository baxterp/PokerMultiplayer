namespace Poker.Game;

public static class PokerEquityCalculator
{
    public const int DefaultSampleCount = 500;

    public static double Calculate(
        IReadOnlyCollection<Card> holeCards,
        IReadOnlyCollection<Card> communityCards,
        int opponentCount,
        int sampleCount = DefaultSampleCount)
    {
        if (holeCards.Count != 2)
        {
            throw new ArgumentException("A player must have exactly two hole cards.", nameof(holeCards));
        }

        if (communityCards.Count > 5)
        {
            throw new ArgumentException("A board cannot contain more than five cards.", nameof(communityCards));
        }

        if (opponentCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(opponentCount));
        }

        if (sampleCount < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(sampleCount));
        }

        if (opponentCount == 0)
        {
            return 1;
        }

        var knownCards = holeCards.Concat(communityCards).ToHashSet();
        if (knownCards.Count != holeCards.Count + communityCards.Count)
        {
            throw new ArgumentException("Hole cards and community cards must be distinct.");
        }

        var unseenCards = (from suit in Enum.GetValues<Suit>()
                           from rank in Enum.GetValues<Rank>()
                           let card = new Card(rank, suit)
                           where !knownCards.Contains(card)
                           select card).ToArray();
        var opponentCardsNeeded = opponentCount * 2;
        var boardCardsNeeded = 5 - communityCards.Count;
        var cardsNeeded = opponentCardsNeeded + boardCardsNeeded;
        if (cardsNeeded > unseenCards.Length)
        {
            throw new ArgumentException("There are not enough unseen cards for the requested opponents.");
        }

        var random = new Random(CreateSeed(holeCards, communityCards, opponentCount));
        var heroCards = holeCards.ToArray();
        var equity = 0d;
        for (var sample = 0; sample < sampleCount; sample++)
        {
            var draw = (Card[])unseenCards.Clone();
            for (var index = 0; index < cardsNeeded; index++)
            {
                var swapIndex = random.Next(index, draw.Length);
                (draw[index], draw[swapIndex]) = (draw[swapIndex], draw[index]);
            }

            var board = communityCards.Concat(draw.Skip(opponentCardsNeeded).Take(boardCardsNeeded)).ToArray();
            var best = HandEvaluator.BestOf(heroCards.Concat(board));
            var heroWins = true;
            var winningPlayers = 1;
            for (var opponent = 0; opponent < opponentCount; opponent++)
            {
                var offset = opponent * 2;
                var opponentValue = HandEvaluator.BestOf(
                    board.Concat([draw[offset], draw[offset + 1]]));
                var comparison = opponentValue.CompareTo(best);
                if (comparison > 0)
                {
                    best = opponentValue;
                    heroWins = false;
                    winningPlayers = 1;
                }
                else if (comparison == 0)
                {
                    winningPlayers++;
                }
            }

            if (heroWins)
            {
                equity += 1d / winningPlayers;
            }
        }

        return equity / sampleCount;
    }

    private static int CreateSeed(
        IEnumerable<Card> holeCards,
        IEnumerable<Card> communityCards,
        int opponentCount)
    {
        var seed = 17;
        foreach (var card in holeCards.Concat(communityCards).OrderBy(card => card.Suit).ThenBy(card => card.Rank))
        {
            seed = unchecked(seed * 31 + (int)card.Rank * 4 + (int)card.Suit);
        }

        return unchecked(seed * 31 + opponentCount);
    }
}
