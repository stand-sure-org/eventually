namespace StandSure.Eventually;

/// <summary>What happened to the entity. The wire token is the lowercase name.</summary>
public enum ChangeVerb
{
    /// <summary>Nothing was persisted: a heartbeat, or a request that consumers fetch and reprocess the entity now.</summary>
    None,
    /// <summary>The entity was created.</summary>
    Create,
    /// <summary>The entity was updated.</summary>
    Update,
    /// <summary>The entity was patched.</summary>
    Patch,
    /// <summary>The entity was archived.</summary>
    Archive,
    /// <summary>The entity was deleted.</summary>
    Delete,
    /// <summary>The entity was purged.</summary>
    Purge,
}
