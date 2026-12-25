using System.Text.Json.Nodes;

namespace Meru.Services.Game;

/// <summary>
/// Progress along a quest map (Location.ClearedSequence). Every kind of node moves it: battles, episodes and maze levels.
/// An alternative route (OverrideLocationNodeMaster) shares the sequence of the node it replaces.
/// </summary>
public sealed class StoryService(GameData data, MissionService missions)
{
    public JsonObject? QuestNode(long questId) => Node("QuestMasterId", questId, null);
    public JsonObject? EpisodeNode(long episodeId, long locationId) => Node("EpisodeMasterId", episodeId, locationId);
    public JsonObject? MazeNode(long mazeId, long level) => data.Rows("LocationNodeMaster")
        .FirstOrDefault(r => GameData.LN(r["MazeMasterId"]) == mazeId && GameData.L(r["MazeLevelNumber"]) == level);

    private JsonObject? Node(string field, long id, long? locationId)
    {
        bool Here(JsonObject n) => locationId is null || GameData.L(n["LocationMasterId"]) == locationId;
        return data.Rows("LocationNodeMaster").FirstOrDefault(r => GameData.LN(r[field]) == id && Here(r))
               ?? data.Rows("OverrideLocationNodeMaster").Where(r => GameData.LN(r[field]) == id)
                   .Select(r => data.Row("LocationNodeMaster", GameData.L(r["LocationNodeMasterId"]))).FirstOrDefault(n => n is not null && Here(n));
    }

    /// <summary>True when the player already cleared everything before this node.</summary>
    public static bool IsReached(PlayerState s, JsonObject node) =>
        GameData.L(node["Sequence"]) <= SocialService.Cleared(s, GameData.L(node["LocationMasterId"])) + 1;

    /// <summary>Marks the node as cleared; true the first time.</summary>
    public bool Clear(PlayerState s, JsonObject node)
    {
        var location = GameData.L(node["LocationMasterId"]);
        var sequence = GameData.L(node["Sequence"]);
        var loc = s.Find("Location", "LocationMasterId", location)
                  ?? s.Create("Location", new() { ["LocationMasterId"] = location, ["ClearedSequence"] = 0, ["LastViewedChangeStageSequence"] = 0, ["DailyTryCount"] = 0 });
        var first = sequence > s.GetL(loc, "ClearedSequence");
        if (first)
        {
            s.Set(loc, "ClearedSequence", (int)sequence);
            s.Set(loc, "SequenceUpdatedAt", PlayerState.Timestamp(DateTimeOffset.UtcNow));
        }
        missions.SetCount(s, MissionCondition.SpecificLocationStageClear, s.GetL(loc, "ClearedSequence"), location);
        return first;
    }
}
