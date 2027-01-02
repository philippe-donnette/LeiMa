namespace LeiMa.Runner.Infrastructure.Persistence;

/// <summary>The identity of this Runner instance as the owner of job leases (ADR 0007). Each start of a process gets a new one.</summary>
internal sealed class WorkerIdentity
{
    /// <summary>Gets the id written into the leases this instance holds.</summary>
    public Guid Id { get; } = Guid.NewGuid();
}
