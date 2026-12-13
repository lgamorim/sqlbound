namespace SqlBound.Migrations;

/// <summary>
/// Selects the migration <c>migrate revert</c> would roll back: the most recently applied one. The
/// selection fails if that migration's files are gone, it ships no down script or one with only
/// comments, or its up-script was
/// edited since it was applied (its down-script may then not undo what ran), so the caller never runs
/// a rollback it cannot honor. The down-script itself is not checksummed, so a rollback can be fixed.
/// </summary>
internal static class MigrationReverter
{
    /// <summary>Chooses the migration to revert.</summary>
    /// <param name="migrations">The migrations on disk, as loaded from the directory.</param>
    /// <param name="applied">The migrations the ledger records as applied.</param>
    /// <returns>The migration to revert, or <see langword="null"/> when nothing is applied.</returns>
    /// <exception cref="MigrationInconsistencyException">
    /// The most recently applied migration is missing from disk, is irreversible, or was edited since it
    /// was applied.
    /// </exception>
    internal static Migration? Plan(IReadOnlyList<Migration> migrations, IReadOnlyList<AppliedMigration> applied)
    {
        if (applied.Count == 0)
        {
            return null;
        }

        var target = applied.OrderByDescending(row => row.Version).First();
        var migration = migrations.FirstOrDefault(candidate => candidate.Version == target.Version);
        if (migration is null)
        {
            throw new MigrationInconsistencyException(
                $"cannot revert {target.Version}_{target.Name}: its migration files are missing.");
        }

        if (migration.Checksum != target.Checksum)
        {
            throw new MigrationInconsistencyException(
                $"cannot revert {migration.Version}_{migration.Name}: it has been modified since it was applied "
                + "(checksum mismatch), so its down script may not undo what ran.");
        }

        if (!migration.IsReversible)
        {
            throw new MigrationInconsistencyException(migration.DownScript is null
                ? $"cannot revert {migration.Version}_{migration.Name}: it is irreversible (no down script)."
                : $"cannot revert {migration.Version}_{migration.Name}: its down script has no SQL, only comments; "
                    + "write the SQL that reverses it, or delete the down file to mark it irreversible.");
        }

        return migration;
    }
}
