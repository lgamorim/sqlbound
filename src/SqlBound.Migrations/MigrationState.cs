namespace SqlBound.Migrations;

/// <summary>A migration's state relative to the ledger, as reported by <c>migrate status</c>.</summary>
public enum MigrationState
{
    /// <summary>Present on disk and applied; the checksums agree.</summary>
    Applied,

    /// <summary>Present on disk, not yet applied, and newer than every applied migration.</summary>
    Pending,

    /// <summary>Applied, but the on-disk up-script no longer matches the applied checksum.</summary>
    Drifted,

    /// <summary>Recorded as applied in the ledger, but no longer present on disk.</summary>
    Missing,

    /// <summary>
    /// Present on disk and not yet applied, but older than a migration that is: <c>migrate run</c>
    /// refuses to apply it, since it would run after migrations written later.
    /// </summary>
    OutOfOrder,
}
