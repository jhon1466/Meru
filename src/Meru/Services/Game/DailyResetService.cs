namespace Meru.Services.Game;

/// <summary>
/// Everything that starts again with the game day (05:00 in Japan), the week (Monday) or the month: missions and mission points,
/// exchange limits (ExchangeMaster.ResetTiming), mining skips, location tries and extracurricular activities.
/// </summary>
public sealed class DailyResetService(GameData data)
{
    private const string Key = "reset-day";
    private const int BaseActivitySlots = 5; // both official captures list 5 activities at VIP 0

    public static string Today => PlayerState.GameDay(DateTimeOffset.UtcNow).ToString("yyyy-MM-dd");

    /// <summary>Applies the pending resets. The returned action records them and must run after the state is saved.</summary>
    public Action Apply(PlayerState s)
    {
        var today = PlayerState.GameDay(DateTimeOffset.UtcNow);
        var last = s.GetFlag(Key) is { Length: > 0 } f ? f : s.GetFlag("login-bonus-day");
        if (last == Today && s.GetFlag(Key) == last) return () => { };
        var before = DateTime.TryParse(last, out var d) ? d : DateTime.MinValue;
        if (before < today) Reset(s, Week(before) != Week(today), before.Year != today.Year || before.Month != today.Month);
        return () => s.SetFlag(Key, Today);
    }

    /// <summary>Daily limits again, now (GM Tools). Weekly and monthly ones keep their date.</summary>
    public void ResetToday(PlayerState s) => Reset(s, false, false);

    private static DateTime Week(DateTime d) => d < DateTime.MinValue.AddDays(7) ? DateTime.MinValue : d.AddDays(-(((int)d.DayOfWeek + 6) % 7));

    private void Reset(PlayerState s, bool week, bool month)
    {
        foreach (var m in s.All("Mission").ToList())
        {
            // MissionCategories: 1/2 daily, 6 event daily, 9 group daily; 3/4 weekly, 10 group weekly
            var due = s.GetL(m, "Category") switch { 1 or 2 or 6 or 9 => true, 3 or 4 or 10 => week, _ => false };
            if (!due) continue;
            var first = data.Rows("MissionStageMaster").Where(r => GameData.L(r["MissionMasterId"]) == s.GetL(m, "MissionMasterId"))
                .OrderBy(r => GameData.L(r["MissionStageOrder"])).FirstOrDefault();
            s.Set(m, "CurrentCount", 0L);
            s.Set(m, "ClearedStageOrder", 0);
            s.Set(m, "RewardReceivedStageOrder", 0);
            s.Set(m, "IsCleared", false);
            s.Set(m, "IsRewardReceived", false);
            if (first is not null) s.Set(m, "CurrentStageId", GameData.L(first["Id"]));
        }
        foreach (var p in s.All("MissionPoint").ToList())
        {
            var type = GameData.L(data.Row("MissionPointMaster", s.GetL(p, "MissionPointMasterId"))?["Type"]);
            if (type == 1 || (type == 2 && week)) s.Set(p, "Quantity", 0L);
        }
        foreach (var e in s.All("ExchangeThing").Where(e => s.GetL(e, "Quantity") > 0).ToList())
        {
            if (data.Row("ExchangeThingMaster", s.GetL(e, "ExchangeThingMasterId"))?["AllowAutoReset"]?.GetValue<bool>() != true) continue;
            var timing = GameData.L(data.Row("ExchangeMaster", s.GetL(e, "ExchangeMasterId"))?["ResetTiming"]);
            if (timing == 1 || (timing == 2 && week) || (timing == 3 && month)) s.Set(e, "Quantity", 0);
        }
        foreach (var m in s.All("Mining").Where(m => s.GetL(m, "TodaySkipCount") > 0).ToList()) s.Set(m, "TodaySkipCount", 0);
        foreach (var l in s.All("Location").Where(l => s.GetL(l, "DailyTryCount") > 0).ToList()) s.Set(l, "DailyTryCount", 0);
        foreach (var v in s.All("Volunteer").Where(v => s.Get(v, "StartedAt") is null).ToList()) Draw(s, v);
        EnsureActivities(s);
    }

    /// <summary>5 activities plus VolunteerAdditionalSlotMaster for the VIP rank.</summary>
    public void EnsureActivities(PlayerState s)
    {
        var vip = s.All("VipRank").Select(v => s.GetL(v, "Rank")).FirstOrDefault();
        var slots = BaseActivitySlots + data.Rows("VolunteerAdditionalSlotMaster").Where(r => GameData.L(r["VipRank"]) <= vip).Sum(r => GameData.L(r["AdditionalSlot"]));
        for (var n = s.All("Volunteer").Count(); n < slots; n++)
            Draw(s, s.Create("Volunteer", new() { ["VolunteerMasterId"] = 0L, ["CompletedCount"] = 0 }));
    }

    /// <summary>
    /// Puts a new activity in the slot. The official odds are unknown: every activity that the player's students can fill has the same chance.
    /// </summary>
    public void Draw(PlayerState s, GameObject slot)
    {
        var used = s.All("Volunteer").Select(v => s.GetL(v, "VolunteerMasterId")).ToHashSet();
        var owned = s.All("Character").Select(c => (Rarity: s.GetL(c, "CharacterRarity"),
            Attribute: GameData.L(data.Row("CharacterMaster", s.GetL(c, "CharacterMasterId"))?["Attribute"]))).ToList();
        var options = data.Rows("VolunteerMaster").Where(r => !used.Contains(GameData.L(r["Id"])) && Enumerable.Range(1, (int)GameData.L(r["SlotQuantity"]))
            .All(i => owned.Any(c => Fits(r, i, c.Rarity, c.Attribute)))).ToList();
        if (options.Count == 0) return;
        s.Set(slot, "VolunteerMasterId", GameData.L(options[Random.Shared.Next(options.Count)]["Id"]));
        s.Set(slot, "CompletedCount", 0);
    }

    /// <summary>Slot conditions of VolunteerMaster: minimum rarity and, if set, the attribute.</summary>
    public static bool Fits(System.Text.Json.Nodes.JsonObject activity, int slot, long rarity, long attribute) =>
        rarity >= GameData.L(activity[$"Slot{slot}Rarity"]) &&
        (GameData.LN(activity[$"Slot{slot}Attribute"]) is not { } a || a == attribute);
}
