using NUnit.Framework;
using Poker.Game;

namespace Poker.BrowserTests;

[TestFixture]
public sealed class PokerEliminationTests
{
    [Test]
    public void BrokePlayerIsEliminatedAfterLosingAllInAndHostPassesToSurvivor()
    {
        var room = PokerRoom.Create("1234", "Alice", "alice", DateTimeOffset.UtcNow);
        var eliminatedPlayer = room.Players[0];
        var survivor = room.Join("Bob", "bob");
        eliminatedPlayer.Chips = PokerRoom.AnteAmount;
        survivor.Chips = PokerRoom.AnteAmount * 2;

        room.StartHand(room.HostPlayerId);

        eliminatedPlayer.HoleCards.Clear();
        eliminatedPlayer.HoleCards.AddRange([new Card(Rank.Two, Suit.Clubs), new Card(Rank.Three, Suit.Clubs)]);
        survivor.HoleCards.Clear();
        survivor.HoleCards.AddRange([new Card(Rank.Ace, Suit.Spades), new Card(Rank.Ace, Suit.Hearts)]);
        room.Deck =
        [
            new Card(Rank.King, Suit.Clubs), // river
            new Card(Rank.Five, Suit.Hearts), // burn
            new Card(Rank.Jack, Suit.Hearts), // turn
            new Card(Rank.Three, Suit.Diamonds), // burn
            new Card(Rank.Nine, Suit.Spades), // flop
            new Card(Rank.Seven, Suit.Diamonds), // flop
            new Card(Rank.Four, Suit.Clubs), // flop
            new Card(Rank.Two, Suit.Diamonds) // burn
        ];

        room.Act(survivor.Id, PlayerAction.Check);

        Assert.That(eliminatedPlayer.HasLeft, Is.True);
        Assert.That(eliminatedPlayer.ConnectionId, Is.Null);
        Assert.That(room.ActivePlayers, Is.EquivalentTo([survivor]));
        Assert.That(room.HostPlayerId, Is.EqualTo(survivor.Id));
        Assert.That(room.WinnerPlayerId, Is.EqualTo(survivor.Id));
        Assert.That(room.Phase, Is.EqualTo(GamePhase.Closed));
        Assert.That(room.ViewFor(survivor.Id).Players.Select(player => player.Id), Is.EquivalentTo([survivor.Id]));
    }
}
