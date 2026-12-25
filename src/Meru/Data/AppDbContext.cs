using Microsoft.EntityFrameworkCore;
using Meru.Data.Entities;

namespace Meru.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<PlayerProfile> PlayerProfiles => Set<PlayerProfile>();
    public DbSet<UserSession> UserSessions => Set<UserSession>();
    public DbSet<PlayerCharacter> PlayerCharacters => Set<PlayerCharacter>();
    public DbSet<PlayerItem> PlayerItems => Set<PlayerItem>();
    public DbSet<PlayerParty> PlayerParties => Set<PlayerParty>();
    public DbSet<PlayerProgress> PlayerProgresses => Set<PlayerProgress>();
    public DbSet<PlayerDataObject> PlayerDataObjects => Set<PlayerDataObject>();

    public DbSet<Friendship> Friendships => Set<Friendship>();
    public DbSet<Circle> Circles => Set<Circle>();
    public DbSet<CircleMembership> CircleMemberships => Set<CircleMembership>();
    public DbSet<RankingAchievement> RankingAchievements => Set<RankingAchievement>();
    public DbSet<RankingReceipt> RankingReceipts => Set<RankingReceipt>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Friendship>().HasKey(x => new { x.FromId, x.ToId });
        modelBuilder.Entity<Circle>().HasKey(x => x.Code);
        modelBuilder.Entity<CircleMembership>().HasKey(x => new { x.AccountId, x.Code });
        modelBuilder.Entity<RankingAchievement>().HasKey(x => new { x.RankingId, x.GoalOrder, x.AccountId });
        modelBuilder.Entity<RankingReceipt>().HasKey(x => new { x.RankingId, x.GoalOrder, x.AccountId });
        modelBuilder.Entity<PlayerDataObject>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.HasIndex(x => new { x.AccountId, x.Tag, x.ObjectId });
        });

        modelBuilder.Entity<Account>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.HasIndex(x => x.NormalizedUsername).IsUnique();
            entity.HasIndex(x => x.ErolabsUserId).IsUnique();
            entity.HasIndex(x => x.GameAccountId).IsUnique();
            entity.HasIndex(x => x.UserCode).IsUnique();

            entity.HasOne(x => x.Profile)
                .WithOne(p => p.Account)
                .HasForeignKey<PlayerProfile>(p => p.AccountId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PlayerProfile>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.HasIndex(x => x.UserCode).IsUnique();
        });

        modelBuilder.Entity<UserSession>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.HasIndex(x => x.AccessToken).IsUnique();
            entity.HasIndex(x => x.RefreshToken).IsUnique();
            entity.HasIndex(x => x.GameSessionToken);

            entity.HasOne(x => x.Account)
                .WithMany(a => a.Sessions)
                .HasForeignKey(s => s.AccountId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PlayerCharacter>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.HasIndex(x => new { x.AccountId, x.CharacterMasterId }).IsUnique();
        });

        modelBuilder.Entity<PlayerItem>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.HasIndex(x => new { x.AccountId, x.ItemMasterId }).IsUnique();
        });

        modelBuilder.Entity<PlayerParty>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.HasIndex(x => new { x.AccountId, x.PartyNumber }).IsUnique();
        });

        modelBuilder.Entity<PlayerProgress>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.HasIndex(x => x.AccountId).IsUnique();
        });
    }
}
