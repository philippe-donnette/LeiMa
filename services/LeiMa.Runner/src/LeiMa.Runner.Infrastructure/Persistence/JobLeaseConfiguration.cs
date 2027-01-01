using LeiMa.Runner.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace LeiMa.Runner.Infrastructure.Persistence;

/// <summary>Maps <see cref="JobLease"/> to the <c>job_leases</c> table.</summary>
internal sealed class JobLeaseConfiguration : IEntityTypeConfiguration<JobLease>
{
    /// <summary>Configures the table, its key and the link to the job, which takes the lease with it when it is deleted.</summary>
    /// <param name="builder">The builder for the lease entity.</param>
    public void Configure(EntityTypeBuilder<JobLease> builder)
    {
        builder.ToTable("job_leases");

        builder.HasKey(lease => lease.JobId);
        builder.Property(lease => lease.JobId).ValueGeneratedNever();

        builder.HasOne<Job>()
            .WithOne()
            .HasForeignKey<JobLease>(lease => lease.JobId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
