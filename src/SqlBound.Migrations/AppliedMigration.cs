namespace SqlBound.Migrations;

/// <summary>A migration that the ledger records as already applied to the database.</summary>
/// <param name="Version">The migration's timestamp version.</param>
/// <param name="Name">The migration's name slug, as it was when applied.</param>
/// <param name="Checksum">The SHA-256 checksum of the up-script that was applied.</param>
/// <param name="AppliedOnUtc">When the migration was applied, in UTC. A local time is converted to
/// UTC, and a time of unspecified kind is taken as UTC.</param>
/// <param name="ExecutionMs">How long the up-script took to run, in milliseconds.</param>
public sealed record AppliedMigration(
    long Version, string Name, string Checksum, DateTime AppliedOnUtc, long ExecutionMs)
{
    // Normalized here so every ledger writes, and every caller reads, the same instant: a provider
    // that reads a stored time back as Unspecified, or shifts a Local one by its session zone,
    // cannot change it.
    private readonly DateTime _appliedOnUtc = ToUtc(AppliedOnUtc);

    /// <summary>
    /// When the migration was applied, always of <see cref="DateTimeKind.Utc"/>. A local time is
    /// converted to UTC, and a time of unspecified kind is taken as UTC.
    /// </summary>
    public DateTime AppliedOnUtc
    {
        get => _appliedOnUtc;
        init => _appliedOnUtc = ToUtc(value);
    }

    private static DateTime ToUtc(DateTime time) => time.Kind switch
    {
        DateTimeKind.Utc => time,
        DateTimeKind.Local => time.ToUniversalTime(),
        _ => DateTime.SpecifyKind(time, DateTimeKind.Utc),
    };
}
