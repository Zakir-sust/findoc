using Microsoft.EntityFrameworkCore;
using FinDoc.Core.Documents;
using FinDoc.Core.Usage;

namespace FinDoc.Core.Data;

public class FinDocDbContext(DbContextOptions<FinDocDbContext> options) : DbContext(options)
{
    /// <summary>
    /// Output size of the embedding model (qwen3-embedding:0.6b = 1024).
    /// Changing models means changing this and adding a migration.
    /// </summary>
    public const int EmbeddingDimensions = 1024;

    public DbSet<Document> Documents => Set<Document>();

    public DbSet<Chunk> Chunks => Set<Chunk>();

    /// <summary>One row per chat-model round trip (C19): tokens, latency, cost. Read by GET /stats.</summary>
    public DbSet<ModelCall> ModelCalls => Set<ModelCall>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // CREATE EXTENSION IF NOT EXISTS vector
        modelBuilder.HasPostgresExtension("vector");

        modelBuilder.Entity<Document>(e =>
        {
            e.Property(d => d.FileName).HasMaxLength(260);
            e.Property(d => d.StoragePath).HasMaxLength(1024);
            e.Property(d => d.Status).HasConversion<string>().HasMaxLength(20);
            e.HasMany(d => d.Chunks).WithOne(c => c.Document).HasForeignKey(c => c.DocumentId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Chunk>(e =>
        {
            e.Property(c => c.Item).HasMaxLength(100);
            e.Property(c => c.Embedding).HasColumnType($"vector({EmbeddingDimensions})");
            e.HasIndex(c => new { c.DocumentId, c.Ordinal }).IsUnique();

            // Approximate nearest-neighbour index for cosine distance (the <=> operator).
            e.HasIndex(c => c.Embedding)
                .HasMethod("hnsw")
                .HasOperators("vector_cosine_ops");
        });

        modelBuilder.Entity<ModelCall>(e =>
        {
            e.Property(c => c.RequestId).HasMaxLength(100);
            e.Property(c => c.Endpoint).HasMaxLength(200);
            e.Property(c => c.Model).HasMaxLength(100);
            // Dollars to 8 decimals: one gpt-4.1-mini output token costs $0.0000016.
            e.Property(c => c.CostUsd).HasPrecision(18, 8);
            // GET /stats filters by time ("since").
            e.HasIndex(c => c.CreatedAt);
        });
    }
}
