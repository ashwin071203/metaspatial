namespace Metaspatial.Domain.Common;

public abstract class Entity
{
    public Guid Id { get; protected set; } = Guid.CreateVersion7();
}

/// <summary>Marks data that belongs to exactly one workspace (tenant boundary).</summary>
public interface IWorkspaceScoped
{
    Guid WorkspaceId { get; }
}

public sealed class DomainException(string message) : Exception(message);
