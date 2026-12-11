using Microsoft.AspNetCore.SignalR;

namespace Poker.Game;

public sealed class PokerHub(PokerRoomStore store) : Hub
{
    public async Task<JoinedRoom> CreateRoom(string playerName)
    {
        try
        {
            var joined = await store.CreateAsync(playerName, Context.ConnectionId, Context.ConnectionAborted);
            await Groups.AddToGroupAsync(Context.ConnectionId, joined.Code, Context.ConnectionAborted);
            return joined;
        }
        catch (InvalidOperationException exception)
        {
            throw new HubException(exception.Message);
        }
    }

    public async Task<JoinedRoom> CreateSinglePlayerGame(string playerName)
    {
        try
        {
            var joined = await store.CreateSinglePlayerAsync(playerName, Context.ConnectionId, Context.ConnectionAborted);
            await Groups.AddToGroupAsync(Context.ConnectionId, joined.Code, Context.ConnectionAborted);
            return joined;
        }
        catch (InvalidOperationException exception)
        {
            throw new HubException(exception.Message);
        }
    }

    public async Task<JoinedRoom> JoinRoom(string code, string playerName)
    {
        try
        {
            var joined = await store.JoinAsync(code.Trim(), playerName, Context.ConnectionId, Context.ConnectionAborted);
            await Groups.AddToGroupAsync(Context.ConnectionId, joined.Code, Context.ConnectionAborted);
            await BroadcastStateAsync(joined.Code, Context.ConnectionAborted);

            return joined;
        }
        catch (InvalidOperationException exception)
        {
            throw new HubException(exception.Message);
        }
    }

    public Task<GameView> GetState() => store.GetViewForConnectionAsync(Context.ConnectionId, Context.ConnectionAborted);

    public async Task<GameView> StartHand()
    {
        try
        {
            var (code, view) = await store.UpdateForConnectionAsync(
                Context.ConnectionId,
                (room, player) =>
                {
                    room.StartHand(player.Id);
                    room.PlayBotActions();
                },
                Context.ConnectionAborted);
            await BroadcastStateAsync(code, Context.ConnectionAborted);
            return view;
        }
        catch (InvalidOperationException exception)
        {
            throw new HubException(exception.Message);
        }
    }

    public async Task<GameView> Act(string action, long targetContribution = 0)
    {
        if (!Enum.TryParse<PlayerAction>(action, true, out var parsedAction) || !Enum.IsDefined(parsedAction))
        {
            throw new HubException("That action is not supported.");
        }

        try
        {
            var (code, view) = await store.UpdateForConnectionAsync(
                Context.ConnectionId,
                (room, player) =>
                {
                    room.Act(player.Id, parsedAction, targetContribution);
                    room.PlayBotActions();
                },
                Context.ConnectionAborted);
            await BroadcastStateAsync(code, Context.ConnectionAborted);
            return view;
        }
        catch (InvalidOperationException exception)
        {
            throw new HubException(exception.Message);
        }
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        var code = await store.DisconnectAsync(Context.ConnectionId, CancellationToken.None);
        if (code is not null)
        {
            await BroadcastStateAsync(code, CancellationToken.None);
        }

        await base.OnDisconnectedAsync(exception);
    }

    private async Task BroadcastStateAsync(string code, CancellationToken cancellationToken)
    {
        var recipientViews = await store.GetViewsForRoomAsync(code, cancellationToken);
        await Task.WhenAll(recipientViews.Select(recipient =>
            Clients.Client(recipient.ConnectionId).SendAsync("StateChanged", recipient.View, cancellationToken)));
    }
}
