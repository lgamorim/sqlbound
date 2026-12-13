namespace SqlBound.Migrations;

/// <summary>
/// Thrown when <see cref="IMigrationLedger.AcquireLockAsync"/> cannot take the migration lock: for
/// example, when the connection selects no database, or the server refuses the lock. Waiting for
/// another run to release the lock is not an error and does not throw this.
/// </summary>
public sealed class MigrationLockException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="MigrationLockException"/> class.</summary>
    /// <param name="message">Why the lock could not be taken.</param>
    public MigrationLockException(string message)
        : base(message)
    {
    }
}
