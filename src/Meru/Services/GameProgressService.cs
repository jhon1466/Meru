using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Meru.Data;
using Meru.Data.Entities;

namespace Meru.Services;

public sealed class GameProgressService(AppDbContext db, ILogger<GameProgressService> logger)
{
    private static readonly int[] StarterCharacterMasterIds = [1001, 1002, 1003, 1004, 1005];
    private static readonly int[] GachaPoolMasterIds = [1001, 1002, 1003, 1004, 1005, 1006, 1007, 1008, 1009, 1010];

    public async Task<PlayerProgress> EnsurePlayerInitializedAsync(Account account, CancellationToken ct = default)
    {
        var progress = await db.PlayerProgresses.FirstOrDefaultAsync(p => p.AccountId == account.Id, ct);
        if (progress is null)
        {
            progress = new PlayerProgress
            {
                AccountId = account.Id,
                CurrentChapterId = 1,
                CurrentStageId = 10001,
                MazeId = 1,
                MazeFloor = 1,
                LastMiningAt = DateTimeOffset.UtcNow
            };
            db.PlayerProgresses.Add(progress);
        }

        if (!await db.PlayerCharacters.AnyAsync(c => c.AccountId == account.Id, ct))
        {
            foreach (var masterId in StarterCharacterMasterIds)
            {
                db.PlayerCharacters.Add(new PlayerCharacter
                {
                    AccountId = account.Id,
                    CharacterMasterId = masterId,
                    Level = 1,
                    AffectionLevel = 1,
                    Skill1Level = 1,
                    Skill2Level = 1,
                    Skill3Level = 1
                });
            }
        }

        if (!await db.PlayerItems.AnyAsync(i => i.AccountId == account.Id, ct))
        {
            db.PlayerItems.AddRange(
                new PlayerItem { AccountId = account.Id, ItemMasterId = 1, Quantity = 50000 },   // Gold / Credits
                new PlayerItem { AccountId = account.Id, ItemMasterId = 2, Quantity = 30000 },   // Free Gems
                new PlayerItem { AccountId = account.Id, ItemMasterId = 3, Quantity = 1000 },    // Exp Material
                new PlayerItem { AccountId = account.Id, ItemMasterId = 4, Quantity = 200 }      // Skill Material
            );
        }

        if (!await db.PlayerParties.AnyAsync(p => p.AccountId == account.Id, ct))
        {
            db.PlayerParties.Add(new PlayerParty
            {
                AccountId = account.Id,
                PartyNumber = 1,
                CharacterIdsJson = JsonSerializer.Serialize(StarterCharacterMasterIds),
                MemoryIdsJson = "[]"
            });
        }

        await db.SaveChangesAsync(ct);
        return progress;
    }

    public async Task<PlayerCharacter> LevelUpCharacterAsync(long accountId, long characterIdOrMasterId, int levels = 1, CancellationToken ct = default)
    {
        var ch = await FindOrCreateCharacterAsync(accountId, characterIdOrMasterId, ct);
        ch.Level = Math.Min(200, ch.Level + Math.Max(1, levels));
        ch.Exp += 100L * Math.Max(1, levels);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Character {CharId} leveled up to Lv.{Level} (account={AccountId})", ch.Id, ch.Level, accountId);
        return ch;
    }

    public async Task<PlayerCharacter> LevelUpSkillAsync(long accountId, long characterIdOrMasterId, int skillId, CancellationToken ct = default)
    {
        var ch = await FindOrCreateCharacterAsync(accountId, characterIdOrMasterId, ct);
        switch (skillId % 3)
        {
            case 1: ch.Skill1Level++; break;
            case 2: ch.Skill2Level++; break;
            default: ch.Skill3Level++; break;
        }
        await db.SaveChangesAsync(ct);
        return ch;
    }

    public async Task<PlayerCharacter> GivePresentAsync(long accountId, long characterIdOrMasterId, CancellationToken ct = default)
    {
        var ch = await FindOrCreateCharacterAsync(accountId, characterIdOrMasterId, ct);
        ch.AffectionExp += 100;
        ch.AffectionLevel = Math.Min(50, 1 + (int)(ch.AffectionExp / 100));
        await db.SaveChangesAsync(ct);
        return ch;
    }

    public async Task<PlayerCharacter> LevelUpModuleAsync(long accountId, long moduleId, CancellationToken ct = default)
    {
        var ch = await db.PlayerCharacters.FirstOrDefaultAsync(c => c.AccountId == accountId, ct)
            ?? await FindOrCreateCharacterAsync(accountId, moduleId, ct);
        ch.ModuleLevel++;
        await db.SaveChangesAsync(ct);
        return ch;
    }

    public async Task<PlayerCharacter> LevelUpActuatorAsync(long accountId, long actuatorId, CancellationToken ct = default)
    {
        var ch = await db.PlayerCharacters.FirstOrDefaultAsync(c => c.AccountId == accountId, ct)
            ?? await FindOrCreateCharacterAsync(accountId, actuatorId, ct);
        ch.ActuatorLevel++;
        await db.SaveChangesAsync(ct);
        return ch;
    }

    public async Task<PlayerParty> SavePartyAsync(long accountId, int partyId, string? charactersJson, string? memoriesJson, CancellationToken ct = default)
    {
        var party = await db.PlayerParties.FirstOrDefaultAsync(p => p.AccountId == accountId && p.PartyNumber == partyId, ct);
        if (party is null)
        {
            party = new PlayerParty { AccountId = accountId, PartyNumber = partyId };
            db.PlayerParties.Add(party);
        }

        if (!string.IsNullOrWhiteSpace(charactersJson))
            party.CharacterIdsJson = charactersJson;
        if (!string.IsNullOrWhiteSpace(memoriesJson))
            party.MemoryIdsJson = memoriesJson;

        await db.SaveChangesAsync(ct);
        return party;
    }

    public async Task<List<PlayerCharacter>> RollGachaAsync(long accountId, int gachaId, int count = 10, CancellationToken ct = default)
    {
        var rolled = new List<PlayerCharacter>();
        for (var i = 0; i < Math.Clamp(count, 1, 10); i++)
        {
            var masterId = GachaPoolMasterIds[RandomNumberGenerator.GetInt32(GachaPoolMasterIds.Length)];
            var existing = await db.PlayerCharacters.FirstOrDefaultAsync(
                c => c.AccountId == accountId && c.CharacterMasterId == masterId, ct);

            if (existing is null)
            {
                existing = new PlayerCharacter
                {
                    AccountId = accountId,
                    CharacterMasterId = masterId,
                    Level = 1
                };
                db.PlayerCharacters.Add(existing);
            }
            else
            {
                existing.LimitBreak++;
            }
            rolled.Add(existing);
        }

        await db.SaveChangesAsync(ct);
        logger.LogInformation("Account {AccountId} rolled gacha {GachaId} ({Count} pulls).", accountId, gachaId, rolled.Count);
        return rolled;
    }

    public async Task<PlayerItem> AddOrConsumeItemAsync(long accountId, int itemMasterId, long delta, CancellationToken ct = default)
    {
        var item = await db.PlayerItems.FirstOrDefaultAsync(i => i.AccountId == accountId && i.ItemMasterId == itemMasterId, ct);
        if (item is null)
        {
            item = new PlayerItem { AccountId = accountId, ItemMasterId = itemMasterId, Quantity = 0 };
            db.PlayerItems.Add(item);
        }

        item.Quantity = Math.Max(0, item.Quantity + delta);
        await db.SaveChangesAsync(ct);
        return item;
    }

    public async Task<long> ClaimMiningRewardsAsync(Account account, CancellationToken ct = default)
    {
        var progress = await EnsurePlayerInitializedAsync(account, ct);
        var elapsedMinutes = Math.Max(1, (long)(DateTimeOffset.UtcNow - progress.LastMiningAt).TotalMinutes);
        var rewardGold = Math.Min(100_000, elapsedMinutes * 150);

        progress.LastMiningAt = DateTimeOffset.UtcNow;
        await AddOrConsumeItemAsync(account.Id, 1, rewardGold, ct);
        await db.SaveChangesAsync(ct);
        return rewardGold;
    }

    public async Task MarkEpisodeReadAsync(Account account, int episodeId, CancellationToken ct = default)
    {
        var progress = await EnsurePlayerInitializedAsync(account, ct);
        var list = JsonSerializer.Deserialize<List<int>>(progress.ReadEpisodesJson) ?? [];
        if (!list.Contains(episodeId))
        {
            list.Add(episodeId);
            progress.ReadEpisodesJson = JsonSerializer.Serialize(list);
            await db.SaveChangesAsync(ct);
        }
    }

    public async Task ClaimMissionAsync(Account account, int missionId, CancellationToken ct = default)
    {
        var progress = await EnsurePlayerInitializedAsync(account, ct);
        var list = JsonSerializer.Deserialize<List<int>>(progress.ClaimedMissionsJson) ?? [];
        if (!list.Contains(missionId))
        {
            list.Add(missionId);
            progress.ClaimedMissionsJson = JsonSerializer.Serialize(list);
            await AddOrConsumeItemAsync(account.Id, 2, 100, ct);
            await db.SaveChangesAsync(ct);
        }
    }

    private async Task<PlayerCharacter> FindOrCreateCharacterAsync(long accountId, long idOrMasterId, CancellationToken ct)
    {
        var ch = await db.PlayerCharacters.FirstOrDefaultAsync(
            c => c.AccountId == accountId && (c.Id == idOrMasterId || c.CharacterMasterId == (int)idOrMasterId), ct);

        if (ch is not null)
            return ch;

        ch = new PlayerCharacter
        {
            AccountId = accountId,
            CharacterMasterId = (int)Math.Clamp(idOrMasterId, 1, int.MaxValue),
            Level = 1
        };
        db.PlayerCharacters.Add(ch);
        await db.SaveChangesAsync(ct);
        return ch;
    }
}
