using MessagePack;
using Microsoft.AspNetCore.SignalR;

namespace Meru.Hubs;

/// <summary>Matches Assets.Api.Client.HubResult / HubInitializeResult.</summary>
[MessagePackObject]
public sealed class HubResult
{
    [Key(0)] public bool Success { get; set; } = true;
    [Key(1)] public string? Error { get; set; }
}

/// <summary>
/// /realtime SignalR hub (chat). Minimal: every call succeeds, no messages are pushed.
/// Method names match Assets.GameUi.Hub.RealtimeHub in the client.
/// </summary>
public sealed class RealtimeHub(ILogger<RealtimeHub> logger) : Hub
{
    private static readonly HubResult Ok = new();
    private static int _connected;
    /// <summary>A game is past its title screen: it keeps this connection open until it logs out or closes.</summary>
    public static bool InGame => Volatile.Read(ref _connected) > 0;

    public override Task OnConnectedAsync() { Interlocked.Increment(ref _connected); return base.OnConnectedAsync(); }
    public override Task OnDisconnectedAsync(Exception? exception) { Interlocked.Decrement(ref _connected); return base.OnDisconnectedAsync(exception); }

    private HubResult Log(string name)
    {
        logger.LogInformation("[Realtime] {Method}", name);
        return Ok;
    }

    public HubResult InitializeAsync() => Log(nameof(InitializeAsync));
    public HubResult SubscribeAsync(object? parameters) => Log(nameof(SubscribeAsync));
    public HubResult UnsubscribeAsync(object? parameters) => Log(nameof(UnsubscribeAsync));
    public HubResult SendMessageAsync(object? parameters) => Log(nameof(SendMessageAsync));
    public HubResult ChatBlockUserAsync(object? parameters) => Log(nameof(ChatBlockUserAsync));
    public HubResult ChatUnblockUserAsync(object? parameters) => Log(nameof(ChatUnblockUserAsync));
    public HubResult ReportUserAsync(object? parameters) => Log(nameof(ReportUserAsync));
    public HubResult ChatReadMessageAsync(object? parameters) => Log(nameof(ChatReadMessageAsync));
    public HubResult UpdateProfileAsync() => Log(nameof(UpdateProfileAsync));
    public object? GetLatestMessageAsync() { Log(nameof(GetLatestMessageAsync)); return null; }
    public object? GetCircleLatestMessageAsync() { Log(nameof(GetCircleLatestMessageAsync)); return null; }
}
