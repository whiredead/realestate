using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ProjectAPI.Domain.Crm.Entities;

namespace ProjectAPI.Infrastructure.Configurations;

public class ProspectFollowUpConfiguration : IEntityTypeConfiguration<ProspectFollowUp>
{
    public void Configure(EntityTypeBuilder<ProspectFollowUp> builder)
    {
        builder.ToTable("ProspectFollowUps");
        builder.HasKey(f => f.Id);

        builder.Property(f => f.AssignedToUserId).HasMaxLength(450).IsRequired();
        builder.Property(f => f.CreatedByUserId).HasMaxLength(450).IsRequired();
        builder.Property(f => f.CompletedByUserId).HasMaxLength(450);
        builder.Property(f => f.Note).HasMaxLength(1000).IsRequired();
        builder.Property(f => f.Outcome).HasMaxLength(1000);

        // Contacts are archived, never deleted; a follow-up never outlives its contact silently.
        builder.HasOne(f => f.CrmContact)
            .WithMany()
            .HasForeignKey(f => f.CrmContactId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(f => f.CrmContactId);
        // The reminder job and "à relancer" lists read open follow-ups by due date.
        builder.HasIndex(f => new { f.CompletedAt, f.DueAt });
        builder.HasIndex(f => f.AssignedToUserId);
    }
}
