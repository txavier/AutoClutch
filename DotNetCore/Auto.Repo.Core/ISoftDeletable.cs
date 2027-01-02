namespace AutoClutch.Repo.Core;

/// <summary>
/// Marks an entity that is deleted by setting a flag instead of removing its row.
/// </summary>
public interface ISoftDeletable
{
    /// <summary>Whether the entity is logically deleted.</summary>
    bool IsDeleted { get; set; }
}
