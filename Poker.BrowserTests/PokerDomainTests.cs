using Poker.Game;
using NUnit.Framework;

namespace Poker.BrowserTests;

[TestFixture]
public sealed class PokerDomainTests
{
    [Test]
    public void HandStartsWithFiftyThousandAntePerPlayerAndDealsPrivateCards()
    {
        var room = CreateTwoPlayerRoom();
        room.StartHand(room.HostPlayerId);

        Assert.That(room.Pot, Is.EqualTo(2 * PokerRoom.AnteAmount));
        Assert.That(room.CurrentBet, Is.Zero);
        Assert.That(room.Players.All(player => player.Chips == PokerRoom.StartingChips - PokerRoom.AnteAmount), Is.True);
        Assert.That(room.Players.All(player => player.HandContribution == PokerRoom.AnteAmount), Is.True);
        Assert.That(room.Players.All(player => player.StreetContribution == 0), Is.True);
        Assert.That(room.Players.All(player => player.HoleCards.Count == 2), Is.True);
        Assert.That(room.CurrentPlayerId, Is.EqualTo(room.Players[1].Id));
    }

    [Test]
    public void OpeningBetMustMeetMinimumAndPlayersActInTurn()
    {
        var room = CreateTwoPlayerRoom();
        var host = room.Players[0];
        var guest = room.Players[1];
        room.StartHand(host.Id);

        Assert.Throws<InvalidOperationException>(() => room.Act(host.Id, PlayerAction.Check));
        Assert.Throws<InvalidOperationException>(() => room.Act(guest.Id, PlayerAction.Bet, 9_999));
        room.Act(guest.Id, PlayerAction.Bet, PokerRoom.MinimumBet);
        Assert.That(room.Pot, Is.EqualTo(2 * PokerRoom.AnteAmount + PokerRoom.MinimumBet));
        Assert.That(room.CurrentPlayerId, Is.EqualTo(host.Id));
        room.Act(host.Id, PlayerAction.Call);
        Assert.That(room.CommunityCards, Has.Count.EqualTo(3));
        Assert.That(room.Pot, Is.EqualTo(2 * PokerRoom.AnteAmount + 2 * PokerRoom.MinimumBet));
    }

    [Test]
    public void PreFlopCallContributesTenThousandEvenWhenOpeningBetIsHigher()
    {
        var room = CreateTwoPlayerRoom();
        var host = room.Players[0];
        var guest = room.Players[1];
        room.StartHand(host.Id);

        room.Act(guest.Id, PlayerAction.Bet, 20_000);
        room.Act(host.Id, PlayerAction.Call);

        Assert.That(room.Pot, Is.EqualTo(2 * PokerRoom.AnteAmount + 30_000));
        Assert.That(host.Chips, Is.EqualTo(PokerRoom.StartingChips - PokerRoom.AnteAmount - 10_000));
    }

    [Test]
    public void EquityCalculatorSplitsGuaranteedBoardWinAndIsDeterministic()
    {
        var holeCards = new[]
        {
            new Card(Rank.Two, Suit.Clubs),
            new Card(Rank.Three, Suit.Clubs)
        };
        var communityCards = new[]
        {
            new Card(Rank.Ten, Suit.Hearts), new Card(Rank.Jack, Suit.Hearts),
            new Card(Rank.Queen, Suit.Hearts), new Card(Rank.King, Suit.Hearts),
            new Card(Rank.Ace, Suit.Hearts)
        };

        var equity = PokerEquityCalculator.Calculate(holeCards, communityCards, opponentCount: 2);

        Assert.That(equity, Is.EqualTo(1d / 3).Within(0.000_000_001));
        Assert.That(PokerEquityCalculator.Calculate(holeCards, communityCards, opponentCount: 2), Is.EqualTo(equity));
        Assert.That(PokerEquityCalculator.Calculate(holeCards, communityCards, opponentCount: 0), Is.EqualTo(1d));
    }

    [Test]
    public void HandDescriptionsNamePreFlopPairsAndCompletedHands()
    {
        Card[] pair = [new(Rank.Ace, Suit.Clubs), new(Rank.Ace, Suit.Spades)];
        Card[] fullHouse =
        [
            new(Rank.King, Suit.Clubs), new(Rank.King, Suit.Diamonds), new(Rank.King, Suit.Hearts),
            new(Rank.Two, Suit.Hearts), new(Rank.Two, Suit.Spades)
        ];

        Assert.That(HandEvaluator.DescribeBest(pair), Is.EqualTo("Pair of Aces"));
        Assert.That(HandEvaluator.DescribeBest(fullHouse), Is.EqualTo("Full house, Kings over Twos"));
    }

    [Test]
    public void DisconnectSplitsRemainingStackAcrossOtherPlayers()
    {
        var room = PokerRoom.Create("1234", "Alice", "alice", DateTimeOffset.UtcNow);
        room.Join("Bob", "bob");
        var leaving = room.Join("Charlie", "charlie");

        room.Disconnect("charlie");

        Assert.That(room.ActivePlayers, Has.Count.EqualTo(2));
        Assert.That(room.Players.Single(player => player.Name == "Alice").Chips, Is.EqualTo(1_500_000));
        Assert.That(room.Players.Single(player => player.Name == "Bob").Chips, Is.EqualTo(1_500_000));
        Assert.That(leaving.Chips, Is.Zero);
        Assert.That(leaving.HasLeft, Is.True);
    }

    [Test]
    public void PlayerViewNeverIncludesAnotherPlayersPrivateCards()
    {
        var room = CreateTwoPlayerRoom();
        room.StartHand(room.HostPlayerId);

        var view = room.ViewFor(room.HostPlayerId);

        Assert.That(view.Players.Single(player => player.Id == room.HostPlayerId).HoleCards, Has.Count.EqualTo(2));
        Assert.That(view.Players.Single(player => player.Id == room.HostPlayerId).BestHandName, Is.Not.Null.And.Not.Empty);
        Assert.That(view.Players.Single(player => player.Id != room.HostPlayerId).HoleCards, Is.Null);
        Assert.That(view.Players.Single(player => player.Id != room.HostPlayerId).BestHandName, Is.Null);
        Assert.That(view.PlayerEquity, Is.InRange(0, 1));

        var otherView = room.ViewFor(room.Players[1].Id);
        Assert.That(otherView.PlayerEquity, Is.InRange(0, 1));
        Assert.That(otherView.Players.Single(player => player.Id == room.HostPlayerId).HoleCards, Is.Null);
        Assert.That(otherView.Players.Single(player => player.Id == room.Players[1].Id).BestHandName, Is.Not.Null.And.Not.Empty);
    }

    [Test]
    public void RoomsExpireTwentyFourHoursAfterCreation()
    {
        var created = DateTimeOffset.UtcNow;
        var room = PokerRoom.Create("1234", "Alice", "alice", created);

        Assert.That(room.ExpiresUtc, Is.EqualTo(created.AddHours(24)));
    }

    [Test]
    public void HandEvaluatorRanksStraightFlushAboveFourOfAKindAndHandlesWheel()
    {
        var royalFlush = new[]
        {
            new Card(Rank.Ten, Suit.Hearts), new Card(Rank.Jack, Suit.Hearts),
            new Card(Rank.Queen, Suit.Hearts), new Card(Rank.King, Suit.Hearts),
            new Card(Rank.Ace, Suit.Hearts)
        };
        var wheel = new[]
        {
            new Card(Rank.Ace, Suit.Clubs), new Card(Rank.Two, Suit.Diamonds),
            new Card(Rank.Three, Suit.Hearts), new Card(Rank.Four, Suit.Spades),
            new Card(Rank.Five, Suit.Clubs)
        };
        var quads = new[]
        {
            new Card(Rank.Nine, Suit.Clubs), new Card(Rank.Nine, Suit.Diamonds),
            new Card(Rank.Nine, Suit.Hearts), new Card(Rank.Nine, Suit.Spades),
            new Card(Rank.Ace, Suit.Clubs)
        };

        Assert.That(HandEvaluator.BestOf(royalFlush).Category, Is.EqualTo(HandCategory.StraightFlush));
        Assert.That(HandEvaluator.BestOf(wheel).TieBreakers[0], Is.EqualTo(5));
        Assert.That(HandEvaluator.BestOf(royalFlush).CompareTo(HandEvaluator.BestOf(quads)), Is.GreaterThan(0));
    }

    private static PokerRoom CreateTwoPlayerRoom()
    {
        var room = PokerRoom.Create("1234", "Alice", "alice", DateTimeOffset.UtcNow);
        room.Join("Bob", "bob");
        return room;
    }
}
