namespace Poker.Game;

public enum Suit
{
    Clubs,
    Diamonds,
    Hearts,
    Spades
}

public enum Rank
{
    Two = 2,
    Three,
    Four,
    Five,
    Six,
    Seven,
    Eight,
    Nine,
    Ten,
    Jack,
    Queen,
    King,
    Ace
}

public sealed record Card(Rank Rank, Suit Suit)
{
    public string Label => $"{Rank switch { Rank.Ten => "10", Rank.Jack => "J", Rank.Queen => "Q", Rank.King => "K", Rank.Ace => "A", _ => ((int)Rank).ToString() }}{Suit switch { Suit.Clubs => "♣", Suit.Diamonds => "♦", Suit.Hearts => "♥", _ => "♠" }}";
}

public enum GamePhase
{
    Waiting,
    PreFlop,
    Flop,
    Turn,
    River,
    Complete,
    Closed
}

public enum PlayerAction
{
    Check,
    Call,
    Bet,
    Raise,
    Fold
}

public sealed class PokerPlayer
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public long Chips { get; set; } = 1_000_000;
    public string? ConnectionId { get; set; }
    public bool HasLeft { get; set; }
    public bool IsBot { get; set; }
    public bool Folded { get; set; }
    public bool AllIn { get; set; }
    public List<Card> HoleCards { get; set; } = [];
    public long StreetContribution { get; set; }
    public long HandContribution { get; set; }
}

public sealed record PlayerView(
    Guid Id,
    string Name,
    long Chips,
    bool Folded,
    bool AllIn,
    bool IsConnected,
    IReadOnlyList<Card>? HoleCards,
    long StreetContribution,
    string? BestHandName,
    bool IsBot);

public sealed record GameView(
    string Code,
    GamePhase Phase,
    IReadOnlyList<PlayerView> Players,
    IReadOnlyList<Card> CommunityCards,
    long Pot,
    long CurrentBet,
    long MinimumBet,
    long MinimumRaise,
    Guid? CurrentPlayerId,
    Guid HostPlayerId,
    int HandNumber,
    DateTimeOffset ExpiresUtc,
    string? Message,
    Guid? WinnerPlayerId,
    string? WinnerName,
    IReadOnlyList<string> HandWinnerNames,
    bool IsGameOver,
    long LastActionAmount,
    Guid? LastActionPlayerId,
    long LastActionNumber,
    double? PlayerEquity);
