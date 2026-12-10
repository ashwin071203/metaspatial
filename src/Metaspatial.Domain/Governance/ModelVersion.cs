using Metaspatial.Domain.Common;

namespace Metaspatial.Domain.Governance;

/// <summary>
/// The model registry: every model or solver version that has produced a stored result. Rows are global (they describe code,
/// not tenant data) and are registered the first time a version is used. Runs reference them by key and version.
/// </summary>
public sealed class ModelVersion : Entity
{
    private ModelVersion() { }

    public ModelVersion(string key, string version, string kind, string label, string description, DateTimeOffset now)
    {
        Key = Guard.Text(key, "Model key", 64);
        Version = Guard.Text(version, "Model version", 32);
        Kind = Guard.Text(kind, "Model kind", 32);
        Label = Guard.Text(label, "Label", 120);
        Description = Guard.Text(description, "Description", 1000);
        FirstUsedAt = now;
        LastUsedAt = now;
    }

    public string Key { get; private set; } = "";
    public string Version { get; private set; } = "";
    /// <summary>forecast | optimizer | simulation | embedding | llm</summary>
    public string Kind { get; private set; } = "";
    public string Label { get; private set; } = "";
    public string Description { get; private set; } = "";
    public DateTimeOffset FirstUsedAt { get; private set; }
    public DateTimeOffset LastUsedAt { get; private set; }

    public void Touch(DateTimeOffset now) => LastUsedAt = now;
}
