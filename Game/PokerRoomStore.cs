using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Hosting;

namespace Poker.Game;

public sealed record JoinedRoom(string Code, Guid PlayerId, GameView View);

public sealed class PokerRoomStore : IHostedService
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, PokerRoom> _rooms = new(StringComparer.Ordinal);
    private readonly string _directory;
    private readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public PokerRoomStore(IHostEnvironment environment)
    {
        _directory = Path.Combine(environment.ContentRootPath, "App_Data", "Games");
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_directory);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            foreach (var file in Directory.EnumerateFiles(_directory, "*.json"))
            {
                try
                {
                    var json = await File.ReadAllTextAsync(file, cancellationToken);
                    var room = JsonSerializer.Deserialize<PokerRoom>(json, _jsonOptions);
                    if (room is not null && room.ExpiresUtc > DateTimeOffset.UtcNow && IsValidCode(room.Code))
                    {
                        foreach (var player in room.Players)
                        {
                            player.ConnectionId = null;
                        }

                        _rooms[room.Code] = room;
                    }
                    else
                    {
                        File.Delete(file);
                    }
                }
                catch (JsonException)
                {
                    File.Delete(file);
                }
            }
        }
        finally
        {
            _gate.Release();
        }

        await CleanupExpiredAsync(cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<JoinedRoom> CreateAsync(string name, string connectionId, CancellationToken cancellationToken) =>
        CreateRoomAsync(name, connectionId, singlePlayer: false, cancellationToken);

    public Task<JoinedRoom> CreateSinglePlayerAsync(string name, string connectionId, CancellationToken cancellationToken) =>
        CreateRoomAsync(name, connectionId, singlePlayer: true, cancellationToken);

    private async Task<JoinedRoom> CreateRoomAsync(
        string name,
        string connectionId,
        bool singlePlayer,
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            EnsureConnectionIsFree(connectionId);
            await RemoveExpiredLockedAsync(cancellationToken);
            string code;
            do
            {
                code = RandomNumberGenerator.GetInt32(1000, 10000).ToString();
            } while (_rooms.ContainsKey(code));

            var room = singlePlayer
                ? PokerRoom.CreateSinglePlayer(code, name, connectionId, DateTimeOffset.UtcNow)
                : PokerRoom.Create(code, name, connectionId, DateTimeOffset.UtcNow);
            _rooms.Add(code, room);
            await SaveLockedAsync(room, cancellationToken);
            var player = room.Players[0];
            return new JoinedRoom(room.Code, player.Id, room.ViewFor(player.Id));
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<JoinedRoom> JoinAsync(string code, string name, string connectionId, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            EnsureConnectionIsFree(connectionId);
            var room = await FindRoomLockedAsync(code, cancellationToken);
            var player = room.Join(name, connectionId);
            await SaveLockedAsync(room, cancellationToken);
            return new JoinedRoom(room.Code, player.Id, room.ViewFor(player.Id));
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<(string Code, GameView View)> UpdateForConnectionAsync(
        string connectionId,
        Action<PokerRoom, PokerPlayer> update,
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var (room, player) = FindByConnectionLocked(connectionId);
            if (player.HasLeft)
            {
                throw new InvalidOperationException("You have been eliminated and lost the game.");
            }

            update(room, player);
            await SaveLockedAsync(room, cancellationToken);
            return (room.Code, room.ViewFor(player.Id));
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<GameView> GetViewForConnectionAsync(string connectionId, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var (room, player) = FindByConnectionLocked(connectionId);
            return room.ViewFor(player.Id);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<(string ConnectionId, GameView View)>> GetViewsForRoomAsync(string code, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var room = await FindRoomLockedAsync(code, cancellationToken);
            return room.Players
                .Where(player => player.ConnectionId is not null)
                .Select(player => (player.ConnectionId!, room.ViewFor(player.Id)))
                .ToArray();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<string?> DisconnectAsync(string connectionId, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var room = _rooms.Values.FirstOrDefault(candidate => candidate.Players.Any(player => player.ConnectionId == connectionId));
            if (room is null)
            {
                return null;
            }

            room.Disconnect(connectionId);
            await SaveLockedAsync(room, cancellationToken);
            return room.Code;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task CleanupExpiredAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await RemoveExpiredLockedAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<PokerRoom> FindRoomLockedAsync(string code, CancellationToken cancellationToken)
    {
        if (!IsValidCode(code))
        {
            throw new InvalidOperationException("Enter a valid four-digit room code.");
        }

        await RemoveExpiredLockedAsync(cancellationToken);
        if (!_rooms.TryGetValue(code, out var room))
        {
            throw new InvalidOperationException("That room does not exist or has expired.");
        }

        return room;
    }

    private (PokerRoom Room, PokerPlayer Player) FindByConnectionLocked(string connectionId)
    {
        foreach (var room in _rooms.Values)
        {
            var player = room.Players.FirstOrDefault(candidate => candidate.ConnectionId == connectionId);
            if (player is not null)
            {
                return (room, player);
            }
        }

        throw new InvalidOperationException("You are not currently in a game room.");
    }

    private void EnsureConnectionIsFree(string connectionId)
    {
        if (_rooms.Values.Any(room => room.Players.Any(player => player.ConnectionId == connectionId && !player.HasLeft)))
        {
            throw new InvalidOperationException("This connection is already in a game room.");
        }
    }

    private async Task RemoveExpiredLockedAsync(CancellationToken cancellationToken)
    {
        var expired = _rooms.Values.Where(room => room.ExpiresUtc <= DateTimeOffset.UtcNow).ToArray();
        foreach (var room in expired)
        {
            _rooms.Remove(room.Code);
            var file = GetFilePath(room.Code);
            if (File.Exists(file))
            {
                File.Delete(file);
            }
        }

        foreach (var file in Directory.EnumerateFiles(_directory, "*.json"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_rooms.Values.Any(room => string.Equals(GetFilePath(room.Code), file, StringComparison.OrdinalIgnoreCase)))
            {
                try
                {
                    var json = await File.ReadAllTextAsync(file, cancellationToken);
                    var room = JsonSerializer.Deserialize<PokerRoom>(json, _jsonOptions);
                    if (room is null || room.ExpiresUtc <= DateTimeOffset.UtcNow)
                    {
                        File.Delete(file);
                    }
                }
                catch (JsonException)
                {
                    File.Delete(file);
                }
            }
        }
    }

    private async Task SaveLockedAsync(PokerRoom room, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_directory);
        var temporaryPath = Path.Combine(_directory, $"{room.Code}.{Guid.NewGuid():N}.tmp");
        var json = JsonSerializer.Serialize(room, _jsonOptions);
        try
        {
            await File.WriteAllTextAsync(temporaryPath, json, cancellationToken);
            File.Move(temporaryPath, GetFilePath(room.Code), true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private string GetFilePath(string code) => Path.Combine(_directory, $"{code}.json");

    private static bool IsValidCode(string? code) => code is { Length: 4 } && code.All(char.IsAsciiDigit);
}

public sealed class RoomCleanupService(PokerRoomStore store, ILogger<RoomCleanupService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await store.CleanupExpiredAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Unable to clean up expired poker rooms.");
            }
        }
    }
}
