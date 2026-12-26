using System.Security.Cryptography;

namespace Poker.Game;

public sealed class PokerRoom
{
    public const long StartingChips = 1_000_000;
    public const long MinimumBet = 50_000;
    public const long AnteAmount = 50_000;
    public const int MaximumPlayers = 6;
    public const int MaximumNameLength = 24;
    private static readonly string[] BotNames = ["Avery", "Blake", "Casey", "Drew", "Ellis", "Finley", "Harper", "Jordan", "Kai", "Logan", "Morgan", "Quinn"];

    public string Code { get; set; } = string.Empty;
    public DateTimeOffset CreatedUtc { get; set; }
    public Guid HostPlayerId { get; set; }
    public Guid? ButtonPlayerId { get; set; }
    public Guid? CurrentPlayerId { get; set; }
    public Guid? LastActionPlayerId { get; set; }
    public GamePhase Phase { get; set; } = GamePhase.Waiting;
    public List<PokerPlayer> Players { get; set; } = [];
    public List<Card> CommunityCards { get; set; } = [];
    public List<Card> Deck { get; set; } = [];
    public List<Guid> PendingPlayerIds { get; set; } = [];
    public long Pot { get; set; }
    public long LastPot { get; set; }
    public long CurrentBet { get; set; }
    public long MinimumRaise { get; set; } = MinimumBet;
    public int HandNumber { get; set; }
    public string? Message { get; set; }
    public Guid? WinnerPlayerId { get; set; }
    public List<string> HandWinnerNames { get; set; } = [];
    public long LastActionAmount { get; set; }
    public long LastActionNumber { get; set; }

    public DateTimeOffset ExpiresUtc => CreatedUtc.AddHours(24);
    public IReadOnlyList<PokerPlayer> ActivePlayers => Players.Where(player => !player.HasLeft).ToArray();

    public static PokerRoom Create(string code, string name, string connectionId, DateTimeOffset now)
    {
        var room = new PokerRoom { Code = code, CreatedUtc = now };
        var host = room.NewPlayer(name, connectionId);
        room.Players.Add(host);
        room.HostPlayerId = host.Id;
        return room;
    }

    public static PokerRoom CreateSinglePlayer(string code, string name, string connectionId, DateTimeOffset now)
    {
        var room = Create(code, name, connectionId, now);
        var availableNames = BotNames
            .Where(botName => !string.Equals(botName, name.Trim(), StringComparison.OrdinalIgnoreCase))
            .ToList();
        for (var index = 0; index < 2; index++)
        {
            var nameIndex = RandomNumberGenerator.GetInt32(availableNames.Count);
            room.Players.Add(new PokerPlayer { Name = availableNames[nameIndex], IsBot = true });
            availableNames.RemoveAt(nameIndex);
        }

        return room;
    }

    public PokerPlayer Join(string name, string connectionId)
    {
        ValidateName(name);
        if (Players.Any(player => player.IsBot))
        {
            throw new InvalidOperationException("Solo games cannot be joined by other players.");
        }

        var reconnectingPlayer = ActivePlayers.FirstOrDefault(player =>
            player.ConnectionId is null && string.Equals(player.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
        if (reconnectingPlayer is not null)
        {
            reconnectingPlayer.ConnectionId = connectionId;
            Message = $"{reconnectingPlayer.Name} rejoined the game.";
            return reconnectingPlayer;
        }

        if (Phase is not (GamePhase.Waiting or GamePhase.Complete))
        {
            throw new InvalidOperationException("You can only join before a hand starts or between hands.");
        }

        if (ActivePlayers.Count >= MaximumPlayers)
        {
            throw new InvalidOperationException("This room already has six players.");
        }

        if (ActivePlayers.Any(player => string.Equals(player.Name, name.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("That name is already being used in this room.");
        }

        var player = NewPlayer(name, connectionId);
        Players.Add(player);
        Message = $"{player.Name} joined the game.";
        return player;
    }

    public void StartHand(Guid playerId)
    {
        EnsureHost(playerId);
        if (WinnerPlayerId is not null)
        {
            throw new InvalidOperationException("The game is already over.");
        }

        if (Phase is not (GamePhase.Waiting or GamePhase.Complete))
        {
            throw new InvalidOperationException("A hand is already in progress.");
        }

        var players = ActivePlayers.ToList();
        if (players.Count is < 2 or > MaximumPlayers)
        {
            throw new InvalidOperationException("A game needs two to six players to start.");
        }

        if (players.Any(player => player.Chips <= 0))
        {
            throw new InvalidOperationException("Players need chips to start a hand.");
        }

        HandNumber++;
        Pot = 0;
        LastPot = 0;
        CurrentBet = 0;
        MinimumRaise = MinimumBet;
        CommunityCards.Clear();
        Message = $"Hand {HandNumber} started. Each player posted a £{AnteAmount:N0} ante.";
        HandWinnerNames.Clear();
        LastActionAmount = 0;
        LastActionNumber = 0;
        foreach (var player in Players)
        {
            player.Folded = player.HasLeft;
            player.AllIn = false;
            player.HoleCards.Clear();
            player.StreetContribution = 0;
            player.HandContribution = 0;
        }

        foreach (var player in players)
        {
            var ante = Math.Min(player.Chips, AnteAmount);
            player.Chips -= ante;
            player.HandContribution += ante;
            Pot += ante;
            player.AllIn = player.Chips == 0;
        }

        Deck = CreateDeck();
        var button = players.FirstOrDefault(player => player.Id == ButtonPlayerId) ?? players[0];
        ButtonPlayerId = button.Id;
        foreach (var player in players)
        {
            player.HoleCards.Add(DrawCard());
            player.HoleCards.Add(DrawCard());
        }

        Phase = GamePhase.PreFlop;
        PendingPlayerIds = players.Where(player => !player.AllIn).Select(player => player.Id).ToList();
        if (PendingPlayerIds.Count == 0)
        {
            AdvanceOrRunOut();
        }
        else
        {
            SetNextPlayer(button.Id);
        }
    }

    public void Act(Guid playerId, PlayerAction action, long targetContribution = 0)
    {
        if (Phase is not (GamePhase.PreFlop or GamePhase.Flop or GamePhase.Turn or GamePhase.River))
        {
            throw new InvalidOperationException("There is no active hand to play.");
        }

        if (CurrentPlayerId != playerId)
        {
            throw new InvalidOperationException("It is not your turn.");
        }

        var player = GetActivePlayer(playerId);
        var startingChips = player.Chips;
        LastActionAmount = 0;
        switch (action)
        {
            case PlayerAction.Check:
                if (player.StreetContribution != CurrentBet)
                {
                    throw new InvalidOperationException("You must call, raise, or fold while facing a bet.");
                }
                break;
            case PlayerAction.Call:
                if (player.StreetContribution >= CurrentBet)
                {
                    throw new InvalidOperationException("There is no bet to call.");
                }
                var callAmount = Phase == GamePhase.PreFlop
                    ? MinimumBet
                    : CurrentBet - player.StreetContribution;
                Contribute(player, Math.Min(player.Chips, callAmount));
                break;
            case PlayerAction.Bet:
            case PlayerAction.Raise:
                PlaceBet(player, action, targetContribution);
                break;
            case PlayerAction.Fold:
                player.Folded = true;
                break;
            default:
                throw new InvalidOperationException("That action is not supported.");
        }

        LastActionAmount = startingChips - player.Chips;
        LastActionNumber++;

        PendingPlayerIds.Remove(player.Id);
        LastActionPlayerId = player.Id;
        var actorName = player.IsBot ? $"{player.Name} (bot)" : player.Name;
        Message = action switch
        {
            PlayerAction.Check => $"{actorName} checked.",
            PlayerAction.Call => $"{actorName} called.",
            PlayerAction.Bet => $"{actorName} bet £{targetContribution:N0}.",
            PlayerAction.Raise => $"{actorName} raised to £{targetContribution:N0}.",
            PlayerAction.Fold => $"{actorName} folded.",
            _ => null
        };

        var contenders = Contenders().ToArray();
        if (contenders.Length == 1)
        {
            AwardUncontested(contenders[0]);
            return;
        }

        if (PendingPlayerIds.Count == 0)
        {
            AdvanceOrRunOut();
        }
        else
        {
            SetNextPlayer(player.Id);
        }
    }

    public bool PlayNextBotAction()
    {
        if (!IsHandInProgress() || CurrentPlayerId is not Guid playerId)
        {
            return false;
        }

        var player = ActivePlayers.First(candidate => candidate.Id == playerId);
        if (!player.IsBot)
        {
            return false;
        }

        var opponentCount = Contenders().Count(candidate => candidate.Id != player.Id);
        var equity = PokerEquityCalculator.Calculate(player.HoleCards, CommunityCards, opponentCount);
        if (CurrentBet == 0)
        {
            if (equity >= 0.55 && player.Chips >= MinimumBet)
            {
                var extraBet = (long)(Pot * Math.Max(0, equity - 0.55) * 0.5);
                var betAmount = Math.Min(player.Chips, MinimumBet + extraBet);
                Act(player.Id, PlayerAction.Bet, player.StreetContribution + betAmount);
            }
            else
            {
                Act(player.Id, PlayerAction.Check);
            }

            return true;
        }

        var callAmount = Phase == GamePhase.PreFlop
            ? MinimumBet
            : CurrentBet - player.StreetContribution;
        var effectiveCall = Math.Min(player.Chips, callAmount);
        var potOdds = effectiveCall / (double)(Pot + effectiveCall);
        var maximumTarget = player.StreetContribution + player.Chips;
        if (equity >= 0.65 && maximumTarget > CurrentBet)
        {
            var minimumRaiseTarget = CurrentBet + MinimumRaise;
            var raiseTarget = maximumTarget < minimumRaiseTarget
                ? maximumTarget
                : Math.Min(maximumTarget, minimumRaiseTarget + Pot / 2);
            Act(player.Id, PlayerAction.Raise, raiseTarget);
        }
        else if (equity < Math.Min(0.95, potOdds + 0.02))
        {
            Act(player.Id, PlayerAction.Fold);
        }
        else
        {
            Act(player.Id, PlayerAction.Call);
        }

        return true;
    }

    public void Disconnect(string connectionId)
    {
        var player = Players.FirstOrDefault(candidate => candidate.ConnectionId == connectionId);
        if (player is null)
        {
            return;
        }

        player.ConnectionId = null;
        if (player.HasLeft)
        {
            return;
        }

        player.HasLeft = true;
        player.Folded = true;
        PendingPlayerIds.Remove(player.Id);
        var recipients = ActivePlayers.ToList();
        if (recipients.Count > 0)
        {
            var share = player.Chips / recipients.Count;
            var remainder = player.Chips % recipients.Count;
            for (var index = 0; index < recipients.Count; index++)
            {
                recipients[index].Chips += share + (index < remainder ? 1 : 0);
            }
        }
        player.Chips = 0;

        if (HostPlayerId == player.Id && recipients.Count > 0)
        {
            HostPlayerId = recipients[0].Id;
        }

        Message = $"{player.Name} left. Their remaining chips were split among the other players.";
        if (IsHandInProgress() && !player.IsBot && Players.Any(candidate => candidate.IsBot) &&
            Players.Where(candidate => !candidate.IsBot).All(candidate => candidate.HasLeft))
        {
            // The only human walked away mid-hand: nobody is left to watch the bots, so
            // abandon the hand, return every contribution and let the game end.
            foreach (var contributor in Players.Where(candidate => candidate.HandContribution > 0))
            {
                var refundTo = contributor.HasLeft ? ActivePlayers.FirstOrDefault() : contributor;
                if (refundTo is not null)
                {
                    refundTo.Chips += contributor.HandContribution;
                    Pot -= contributor.HandContribution;
                }

                contributor.HandContribution = 0;
            }

            Pot = 0;
            foreach (var participant in Players)
            {
                participant.StreetContribution = 0;
                participant.AllIn = false;
            }

            CurrentPlayerId = null;
            PendingPlayerIds.Clear();
            Phase = GamePhase.Complete;
            DeclareWinnerIfDecided();
            return;
        }

        if (Phase is GamePhase.PreFlop or GamePhase.Flop or GamePhase.Turn or GamePhase.River)
        {
            var contenders = Contenders().ToArray();
            if (contenders.Length == 1)
            {
                AwardUncontested(contenders[0]);
            }
            else if (PendingPlayerIds.Count == 0)
            {
                AdvanceOrRunOut();
            }
            else if (CurrentPlayerId == player.Id || CurrentPlayerId is null)
            {
                SetNextPlayer(player.Id);
            }
        }
        else if (recipients.Count == 0)
        {
            Phase = GamePhase.Closed;
        }

        if (!IsHandInProgress())
        {
            DeclareWinnerIfDecided();
        }
    }

    public GameView ViewFor(Guid playerId)
    {
        var activePlayer = ActivePlayers.FirstOrDefault(player => player.Id == playerId);
        var reveal = Phase == GamePhase.Complete || WinnerPlayerId is not null;
        var visiblePlayers = ActivePlayers.Select(player =>
        {
            var cardsAreVisible = (reveal && !player.Folded || player.Id == playerId) && player.HoleCards.Count == 2;
            return new PlayerView(
                player.Id,
                player.Name,
                player.Chips,
                player.Folded,
                player.AllIn,
                player.ConnectionId is not null,
                cardsAreVisible ? player.HoleCards.ToArray() : null,
                player.StreetContribution,
                cardsAreVisible ? HandEvaluator.DescribeBest(player.HoleCards.Concat(CommunityCards)) : null,
                player.IsBot);
        }).ToArray();
        double? playerEquity = activePlayer is not null && !activePlayer.Folded && IsHandInProgress()
            ? PokerEquityCalculator.Calculate(
                activePlayer.HoleCards,
                CommunityCards,
                Contenders().Count(player => player.Id != activePlayer.Id))
            : null;

        return new GameView(
            Code,
            Phase,
            visiblePlayers,
            CommunityCards.ToArray(),
            Pot,
            CurrentBet,
            MinimumBet,
            MinimumRaise,
            CurrentPlayerId,
            HostPlayerId,
            HandNumber,
            ExpiresUtc,
            Message,
            WinnerPlayerId,
            Players.FirstOrDefault(player => player.Id == WinnerPlayerId)?.Name,
            HandWinnerNames.ToArray(),
            WinnerPlayerId is not null || Phase == GamePhase.Closed && HandNumber > 0 ||
                Players.FirstOrDefault(player => player.Id == playerId)?.HasLeft == true,
            LastActionAmount,
            LastActionPlayerId,
            LastActionNumber,
            playerEquity);
    }

    private PokerPlayer NewPlayer(string name, string connectionId)
    {
        ValidateName(name);
        return new PokerPlayer { Name = name.Trim(), ConnectionId = connectionId };
    }

    private static void ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > MaximumNameLength)
        {
            throw new InvalidOperationException($"Enter a name between 1 and {MaximumNameLength} characters.");
        }
    }

    private void PlaceBet(PokerPlayer player, PlayerAction action, long target)
    {
        if (target <= player.StreetContribution || target - player.StreetContribution > player.Chips)
        {
            throw new InvalidOperationException("The bet amount is invalid or exceeds your chips.");
        }

        if (action == PlayerAction.Bet)
        {
            if (CurrentBet != 0 || target < MinimumBet)
            {
                throw new InvalidOperationException($"The opening bet must be at least £{MinimumBet:N0}.");
            }
        }
        else
        {
            var minimumTarget = CurrentBet + MinimumRaise;
            if (CurrentBet == 0 || target <= CurrentBet || target < minimumTarget && target - player.StreetContribution != player.Chips)
            {
                throw new InvalidOperationException($"The minimum raise is to £{minimumTarget:N0}.");
            }

            MinimumRaise = target - CurrentBet;
        }

        Contribute(player, target - player.StreetContribution);
        CurrentBet = target;
        PendingPlayerIds = ActivePlayers
            .Where(other => other.Id != player.Id && !other.Folded && !other.AllIn)
            .Select(other => other.Id)
            .ToList();
    }

    private void Contribute(PokerPlayer player, long amount)
    {
        player.Chips -= amount;
        player.StreetContribution += amount;
        player.HandContribution += amount;
        Pot += amount;
        player.AllIn = player.Chips == 0;
    }

    private void AdvanceOrRunOut()
    {
        if (Contenders().Count(player => !player.AllIn) <= 1)
        {
            while (CommunityCards.Count < 5)
            {
                DealNextStreet();
            }

            FinishShowdown();
            return;
        }

        DealNextStreet();
        if (Phase is GamePhase.Complete or GamePhase.Closed)
        {
            return;
        }

        CurrentBet = 0;
        MinimumRaise = MinimumBet;
        foreach (var player in Players)
        {
            player.StreetContribution = 0;
        }

        PendingPlayerIds = Contenders()
            .Where(player => !player.AllIn)
            .Select(player => player.Id)
            .ToList();
        if (PendingPlayerIds.Count == 0)
        {
            AdvanceOrRunOut();
        }
        else
        {
            SetNextPlayer(ButtonPlayerId ?? HostPlayerId);
        }
    }

    private void DealNextStreet()
    {
        if (CommunityCards.Count == 0)
        {
            _ = DrawCard();
            CommunityCards.AddRange([DrawCard(), DrawCard(), DrawCard()]);
            Phase = GamePhase.Flop;
            Message = "The flop is on the table.";
        }
        else if (CommunityCards.Count == 3)
        {
            _ = DrawCard();
            CommunityCards.Add(DrawCard());
            Phase = GamePhase.Turn;
            Message = "The turn card is on the table.";
        }
        else if (CommunityCards.Count == 4)
        {
            _ = DrawCard();
            CommunityCards.Add(DrawCard());
            Phase = GamePhase.River;
            Message = "The river card is on the table.";
        }
        else
        {
            FinishShowdown();
        }
    }

    private void FinishShowdown()
    {
        var contenders = Contenders().ToArray();
        if (contenders.Length == 1)
        {
            AwardUncontested(contenders[0]);
            return;
        }

        LastPot = Pot;
        HandWinnerNames.Clear();
        var levels = Players.Where(player => player.HandContribution > 0)
            .Select(player => player.HandContribution)
            .Distinct()
            .Order()
            .ToArray();
        long previous = 0;
        foreach (var level in levels)
        {
            var contributors = Players.Where(player => player.HandContribution >= level).ToArray();
            var sidePot = (level - previous) * contributors.Length;
            var eligible = contenders.Where(player => player.HandContribution >= level).ToArray();
            if (eligible.Length > 0)
            {
                var best = eligible
                    .Select(player => (Player: player, Value: HandEvaluator.BestOf(player.HoleCards.Concat(CommunityCards))))
                    .OrderByDescending(entry => entry.Value)
                    .ToArray();
                var winners = best.Where(entry => entry.Value.CompareTo(best[0].Value) == 0).Select(entry => entry.Player).ToArray();
                SplitPot(sidePot, winners);
            }

            previous = level;
        }

        CompleteHand();
        if (WinnerPlayerId is null)
        {
            Message = "Showdown complete. Payouts have been awarded.";
        }
    }

    private void AwardUncontested(PokerPlayer winner)
    {
        LastPot = Pot;
        HandWinnerNames.Clear();
        HandWinnerNames.Add(winner.Name);
        winner.Chips += Pot;
        CompleteHand();
        if (WinnerPlayerId is null)
        {
            Message = $"{winner.Name} won the hand because all other players folded or left.";
        }
    }

    private void SplitPot(long amount, IReadOnlyList<PokerPlayer> winners)
    {
        if (winners.Count == 0)
        {
            return;
        }

        var share = amount / winners.Count;
        var remainder = amount % winners.Count;
        for (var index = 0; index < winners.Count; index++)
        {
            winners[index].Chips += share + (index < remainder ? 1 : 0);
            if (!HandWinnerNames.Contains(winners[index].Name, StringComparer.Ordinal))
            {
                HandWinnerNames.Add(winners[index].Name);
            }
        }
    }

    private void CompleteHand()
    {
        Pot = 0;
        CurrentPlayerId = null;
        PendingPlayerIds.Clear();
        CurrentBet = 0;
        foreach (var player in Players)
        {
            player.StreetContribution = 0;
            player.HandContribution = 0;
            player.AllIn = false;
        }

        // Keep all-in players in the current hand so they can win the pot, then
        // eliminate anyone still broke after payouts are complete.
        foreach (var player in Players.Where(player => !player.HasLeft && player.Chips <= 0))
        {
            player.HasLeft = true;
            player.Folded = true;
        }

        if (Players.FirstOrDefault(player => player.Id == HostPlayerId)?.HasLeft == true)
        {
            var nextHost = ActivePlayers.FirstOrDefault();
            if (nextHost is not null)
            {
                HostPlayerId = nextHost.Id;
            }
        }

        Phase = ActivePlayers.Count >= 2 ? GamePhase.Complete : GamePhase.Closed;
        DeclareWinnerIfDecided();
    }

    private void DeclareWinnerIfDecided()
    {
        if (HandNumber == 0 || WinnerPlayerId is not null)
        {
            return;
        }

        var humanPlayers = Players.Where(player => !player.IsBot).ToArray();
        if (Players.Any(player => player.IsBot) && humanPlayers.Length == 1 && humanPlayers[0].HasLeft)
        {
            var botWinner = ActivePlayers.OrderByDescending(player => player.Chips).FirstOrDefault();
            if (botWinner is not null)
            {
                WinnerPlayerId = botWinner.Id;
                Phase = GamePhase.Closed;
                CurrentPlayerId = null;
                PendingPlayerIds.Clear();
                Message = $"{humanPlayers[0].Name} has been eliminated and lost the game. {botWinner.Name} wins the game.";
            }

            return;
        }

        var fundedPlayers = ActivePlayers.Where(player => player.Chips > 0).ToArray();
        if (fundedPlayers.Length != 1)
        {
            return;
        }

        WinnerPlayerId = fundedPlayers[0].Id;
        Phase = GamePhase.Closed;
        CurrentPlayerId = null;
        PendingPlayerIds.Clear();
        Message = $"{fundedPlayers[0].Name} is the game winner!";
    }

    private bool IsHandInProgress() => Phase is GamePhase.PreFlop or GamePhase.Flop or GamePhase.Turn or GamePhase.River;

    private IEnumerable<PokerPlayer> Contenders() => ActivePlayers.Where(player => !player.Folded);

    private PokerPlayer GetActivePlayer(Guid playerId) => ActivePlayers.FirstOrDefault(player => player.Id == playerId)
        ?? throw new InvalidOperationException("You are not in this room.");

    private void EnsureHost(Guid playerId)
    {
        if (HostPlayerId != playerId)
        {
            throw new InvalidOperationException("Only the host can start the next hand.");
        }
    }

    private void SetNextPlayer(Guid afterPlayerId)
    {
        var ordered = ActivePlayers.ToArray();
        if (ordered.Length == 0 || PendingPlayerIds.Count == 0)
        {
            CurrentPlayerId = null;
            return;
        }

        var startIndex = Array.FindIndex(ordered, player => player.Id == afterPlayerId);
        for (var offset = 1; offset <= ordered.Length; offset++)
        {
            var player = ordered[(Math.Max(startIndex, -1) + offset) % ordered.Length];
            if (PendingPlayerIds.Contains(player.Id))
            {
                CurrentPlayerId = player.Id;
                return;
            }
        }

        CurrentPlayerId = null;
    }

    private List<Card> CreateDeck()
    {
        var deck = (from suit in Enum.GetValues<Suit>()
                    from rank in Enum.GetValues<Rank>()
                    select new Card(rank, suit)).ToList();
        for (var index = deck.Count - 1; index > 0; index--)
        {
            var swapIndex = RandomNumberGenerator.GetInt32(index + 1);
            (deck[index], deck[swapIndex]) = (deck[swapIndex], deck[index]);
        }

        return deck;
    }

    private Card DrawCard()
    {
        if (Deck.Count == 0)
        {
            throw new InvalidOperationException("The deck is empty.");
        }

        var index = Deck.Count - 1;
        var card = Deck[index];
        Deck.RemoveAt(index);
        return card;
    }
}
