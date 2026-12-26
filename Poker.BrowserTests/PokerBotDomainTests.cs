using NUnit.Framework;
using Poker.Game;

namespace Poker.BrowserTests;

[TestFixture]
public sealed class PokerBotDomainTests
{
    [Test]
    public void SoloRoomHasHumanHostAndTwoUniquelyNamedBots()
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            var room = PokerRoom.CreateSinglePlayer("1234", "Avery", "conn", DateTimeOffset.UtcNow);
            Assert.That(room.Players, Has.Count.EqualTo(3));
            Assert.That(room.Players.Count(player => player.IsBot), Is.EqualTo(2));
            Assert.That(room.Players[0].IsBot, Is.False);
            Assert.That(room.HostPlayerId, Is.EqualTo(room.Players[0].Id));
            Assert.That(room.Players.Select(player => player.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count(), Is.EqualTo(3));
            Assert.That(room.Players.Where(player => player.IsBot).All(player => player.ConnectionId is null), Is.True);
        }
    }

    [Test]
    public void SoloRoomCannotBeJoinedByAnotherPlayer()
    {
        var room = PokerRoom.CreateSinglePlayer("1234", "Alice", "conn", DateTimeOffset.UtcNow);
        Assert.Throws<InvalidOperationException>(() => room.Join("Zed", "other"));
    }

    [Test]
    public void BotDoesNothingWhenItIsNotTheirTurnOrNoHandIsRunning()
    {
        var room = PokerRoom.CreateSinglePlayer("1234", "Alice", "conn", DateTimeOffset.UtcNow);
        Assert.That(room.PlayNextBotAction(), Is.False);
        room.StartHand(room.HostPlayerId);
        while (room.CurrentPlayerId == room.HostPlayerId)
        {
            Assert.That(room.PlayNextBotAction(), Is.False);
            room.Act(room.HostPlayerId, room.CurrentBet == 0 ? PlayerAction.Check : PlayerAction.Call);
        }
    }

    [Test]
    public void BotsPlayThousandsOfHandsWithoutErrorsAndConserveChips()
    {
        var failures = new List<string>();
        for (var game = 0; game < 20; game++)
        {
            var room = PokerRoom.CreateSinglePlayer("1234", "Alice", "conn", DateTimeOffset.UtcNow);
            foreach (var player in room.Players)
            {
                player.IsBot = true; // let bots play every seat, including the human's
            }

            var total = room.Players.Sum(player => player.Chips);
            for (var hand = 0; hand < 40 && room.Phase is GamePhase.Waiting or GamePhase.Complete; hand++)
            {
                try
                {
                    room.StartHand(room.HostPlayerId);
                    var guard = 0;
                    while (room.CurrentPlayerId is not null)
                    {
                        Assert.That(room.PlayNextBotAction(), Is.True);
                        Assert.That(++guard, Is.LessThan(200), "Betting never terminated.");
                        var inPlay = room.Players.Sum(player => player.Chips) + room.Pot;
                        Assert.That(inPlay, Is.EqualTo(total), "Chips were created or destroyed mid-hand.");
                    }

                    Assert.That(room.Pot, Is.Zero);
                    Assert.That(room.Players.Sum(player => player.Chips), Is.EqualTo(total));
                    Assert.That(room.Players.All(player => player.Chips >= 0), Is.True);
                    Assert.That(room.Phase, Is.AnyOf(GamePhase.Complete, GamePhase.Closed));
                }
                catch (Exception exception)
                {
                    failures.Add($"game {game} hand {hand}: {exception.GetType().Name}: {exception.Message}");
                    break;
                }
            }
        }

        Assert.That(failures, Is.Empty, string.Join(Environment.NewLine, failures.Take(10)));
    }

    [Test]
    public void BotGameEndsWithExactlyOneFundedWinner()
    {
        var finished = 0;
        for (var game = 0; game < 15; game++)
        {
            var room = PokerRoom.CreateSinglePlayer("1234", "Alice", "conn", DateTimeOffset.UtcNow);
            foreach (var player in room.Players)
            {
                player.IsBot = true;
            }

            for (var hand = 0; hand < 400 && room.Phase is GamePhase.Waiting or GamePhase.Complete; hand++)
            {
                room.StartHand(room.HostPlayerId);
                while (room.CurrentPlayerId is not null)
                {
                    room.PlayNextBotAction();
                }
            }

            if (room.Phase == GamePhase.Closed)
            {
                finished++;
                Assert.That(room.WinnerPlayerId, Is.Not.Null);
                Assert.That(room.ActivePlayers.Count(player => player.Chips > 0), Is.EqualTo(1));
            }
        }

        Assert.That(finished, Is.GreaterThan(0));
    }

    [Test]
    public void HumanEliminationEndsSoloGameWithBotWinner()
    {
        var room = PokerRoom.CreateSinglePlayer("1234", "Alice", "alice", DateTimeOffset.UtcNow);
        var human = room.Players[0];
        room.Disconnect("alice");
        Assert.That(human.HasLeft, Is.True);
        Assert.That(room.ViewFor(human.Id).IsGameOver, Is.True);
    }

    [Test]
    public void HumanLeavingMidHandAfterStartEndsGameAndBotsDoNotActAfterwards()
    {
        var room = PokerRoom.CreateSinglePlayer("1234", "Alice", "alice", DateTimeOffset.UtcNow);
        room.StartHand(room.HostPlayerId);
        room.Disconnect("alice");
        Assert.That(room.WinnerPlayerId, Is.Not.Null);
        Assert.That(room.Phase, Is.EqualTo(GamePhase.Closed));
        Assert.That(room.PlayNextBotAction(), Is.False);
        Assert.That(room.Players.Sum(player => player.Chips) + room.Pot, Is.EqualTo(3 * PokerRoom.StartingChips));
    }

    [Test]
    public void HumanShovingAllInEveryHandNeverLeavesTheHandStuck()
    {
        for (var game = 0; game < 12; game++)
        {
            var room = PokerRoom.CreateSinglePlayer("1234", "Alice", "alice", DateTimeOffset.UtcNow);
            var human = room.Players[0];
            var total = room.Players.Sum(player => player.Chips);
            for (var hand = 0; hand < 30 && room.Phase is GamePhase.Waiting or GamePhase.Complete; hand++)
            {
                room.StartHand(room.HostPlayerId);
                for (var step = 0; step < 100 && room.CurrentPlayerId is not null; step++)
                {
                    if (room.CurrentPlayerId == human.Id)
                    {
                        if (human.StreetContribution + human.Chips > room.CurrentBet && human.Chips > 0 &&
                            (room.CurrentBet > 0 || human.Chips >= PokerRoom.MinimumBet))
                        {
                            room.Act(human.Id, room.CurrentBet == 0 ? PlayerAction.Bet : PlayerAction.Raise,
                                human.StreetContribution + human.Chips);
                        }
                        else
                        {
                            room.Act(human.Id, human.StreetContribution < room.CurrentBet ? PlayerAction.Call : PlayerAction.Check);
                        }
                    }
                    else
                    {
                        var cur = room.Players.First(p => p.Id == room.CurrentPlayerId);
                        Assert.That(room.PlayNextBotAction(), Is.True, $"phase {room.Phase} cur {cur.Name} bot={cur.IsBot} left={cur.HasLeft} folded={cur.Folded} chips={cur.Chips} bet={room.CurrentBet}");
                    }
                }

                Assert.That(room.CurrentPlayerId, Is.Null, $"game {game} hand {hand} never finished ({room.Phase})");
                Assert.That(room.Phase, Is.AnyOf(GamePhase.Complete, GamePhase.Closed), $"game {game} hand {hand}");
                Assert.That(room.Players.Sum(player => player.Chips), Is.EqualTo(total), $"game {game} hand {hand}");
            }
        }
    }
}
