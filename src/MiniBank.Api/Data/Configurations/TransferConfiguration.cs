using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MiniBank.Api.Features.Transfers;

namespace MiniBank.Api.Data.Configurations;

public sealed class TransferConfiguration : IEntityTypeConfiguration<Transfer>
{
    public void Configure(EntityTypeBuilder<Transfer> builder)
    {
        builder.ToTable("transfers");

        builder.HasKey(t => t.Id);

        builder.Property(t => t.Id)
            .HasColumnName("id");

        builder.Property(t => t.Reference)
            .HasColumnName("reference")
            .HasMaxLength(40)
            .IsRequired();

        builder.Property(t => t.Type)
            .HasColumnName("type")
            .HasConversion<string>()
            .HasMaxLength(16)
            .IsRequired();

        builder.Property(t => t.SourceAccountId)
            .HasColumnName("source_account_id");

        builder.Property(t => t.TargetAccountId)
            .HasColumnName("target_account_id");

        builder.Property(t => t.Amount)
            .HasColumnName("amount")
            .HasPrecision(19, 2)
            .IsRequired();

        builder.Property(t => t.Currency)
            .HasColumnName("currency")
            .HasMaxLength(3)
            .IsRequired();

        builder.Property(t => t.Narration)
            .HasColumnName("narration")
            .HasMaxLength(250);

        builder.Property(t => t.Status)
            .HasColumnName("status")
            .HasConversion<string>()
            .HasMaxLength(16)
            .IsRequired();

        builder.Property(t => t.FailureCode)
            .HasColumnName("failure_code")
            .HasMaxLength(64);

        builder.Property(t => t.FailureReason)
            .HasColumnName("failure_reason")
            .HasMaxLength(500);

        builder.Property(t => t.IdempotencyKey)
            .HasColumnName("idempotency_key")
            .HasMaxLength(128)
            .IsRequired();

        builder.Property(t => t.CorrelationId)
            .HasColumnName("correlation_id")
            .HasMaxLength(128)
            .IsRequired();

        builder.Property(t => t.CreatedAt)
            .HasColumnName("created_at")
            .IsRequired();

        builder.Property(t => t.ProcessedAt)
            .HasColumnName("processed_at");

        builder.HasIndex(t => t.Reference)
            .IsUnique()
            .HasDatabaseName("ix_transfers_reference");

        builder.HasIndex(t => t.IdempotencyKey)
            .IsUnique()
            .HasDatabaseName("ix_transfers_idempotency_key");

        builder.HasIndex(t => new { t.SourceAccountId, t.CreatedAt })
            .HasDatabaseName("ix_transfers_source_account_id_created_at");

        builder.HasIndex(t => new { t.TargetAccountId, t.CreatedAt })
            .HasDatabaseName("ix_transfers_target_account_id_created_at");

        builder.HasOne(t => t.SourceAccount)
            .WithMany()
            .HasForeignKey(t => t.SourceAccountId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(t => t.TargetAccount)
            .WithMany()
            .HasForeignKey(t => t.TargetAccountId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
