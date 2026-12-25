using System.Collections.Concurrent;
using Meru.Data;
using Meru.Protocol;
using Microsoft.EntityFrameworkCore;

namespace Meru.Services.Game;

/// <summary>
/// What the GM Tools changed while the account is playing. The game applies the updated objects that come with any answer, so
/// they travel with the next one it asks for and it does not have to log in again.
/// </summary>
public static class LiveChanges
{
    /// <summary>Accounts whose game has already loaded its data, with the ids of the objects it still has to be told about.</summary>
    private static readonly ConcurrentDictionary<long, HashSet<long>> Games = new();

    /// <summary>The game is about to read everything: nothing is pending.</summary>
    public static void Loaded(long account) => Games[account] = [];
    /// <summary>A game is starting. Until it has read its data it cannot take changes.</summary>
    public static void Starting(long account) => Games.TryRemove(account, out _);

    public static void Add(long account, IEnumerable<long> objects)
    {
        if (!Games.TryGetValue(account, out var pending)) return;
        lock (pending) pending.UnionWith(objects);
    }

    /// <summary>The Present entries to send with this answer, as they are now in the database. Null when there are none.</summary>
    public static async Task<object[]?> TakeAsync(HttpContext ctx)
    {
        if (!Games.Values.Any(p => { lock (p) return p.Count > 0; })) return null;
        var session = await ctx.RequestServices.GetRequiredService<AuthService>().ValidateAccessTokenAsync(ctx.Request.Headers.Authorization.ToString(), ctx.RequestAborted);
        if (session is null || !Games.TryGetValue(session.AccountId, out var pending)) return null;
        HashSet<long> ids;
        lock (pending) { if (pending.Count == 0) return null; ids = [.. pending]; pending.Clear(); }
        var db = ctx.RequestServices.GetRequiredService<AppDbContext>();
        var rows = await db.PlayerDataObjects.AsNoTracking().Where(x => x.AccountId == session.AccountId).OrderBy(x => x.Id).ToListAsync(ctx.RequestAborted);
        return rows.Where(r => ids.Contains(r.ObjectId)).Select(r => (object)new object[] { r.Tag, new RawMsgPack(r.Payload) }).ToArray();
    }
}
