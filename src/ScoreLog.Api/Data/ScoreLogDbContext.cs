using Microsoft.EntityFrameworkCore;
using ScoreLog.Api.Domain;

namespace ScoreLog.Api.Data;

/// <summary>EF Core context for the leaderboard database.</summary>
public sealed class ScoreLogDbContext(DbContextOptions<ScoreLogDbContext> options) : DbContext(options)
{
    /// <summary>Registered players.</summary>
    public DbSet<Player> Players => Set<Player>();

    /// <summary>Started and finished matches.</summary>
    public DbSet<Match> Matches => Set<Match>();

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<Player>(player =>
        {
            player.HasKey(p => p.Id);
            player.Property(p => p.Name).HasMaxLength(Player.NameMaxLength);
            player.Property(p => p.NormalizedName).HasMaxLength(Player.NameMaxLength);
            player.HasIndex(p => p.NormalizedName).IsUnique();
        });

        modelBuilder.Entity<Match>(match =>
        {
            match.HasKey(m => m.Id);
            match.HasOne(m => m.Player).WithMany().HasForeignKey(m => m.PlayerId).OnDelete(DeleteBehavior.Cascade);
            match.Property(m => m.Status).HasConversion<string>().HasMaxLength(16);
            match.Property(m => m.RejectionReason).HasMaxLength(Match.RejectionReasonMaxLength);

            // Serves the leaderboard query: best accepted score per player, earliest achievement first.
            match.HasIndex(m => new { m.PlayerId, m.Score, m.FinishedAt })
                .IsDescending(false, true, false)
                .HasFilter("status = 'Accepted'")
                .HasDatabaseName("ix_matches_leaderboard");
        });
    }
}
