using System.Data.Common;
using SqlBound.Migrations;

namespace SqlBound.Cli;

/// <summary>
/// Runs <c>database create</c> and <c>database drop</c> against the resolved provider's
/// <see cref="IDatabaseAdmin"/>. Drop cannot be undone, so it names the target and asks first; it
/// runs unasked only with <c>--yes</c>, and without that flag it refuses when no one can answer.
/// </summary>
internal static class DatabaseRunner
{
    public static async Task<int> CreateAsync(
        string databaseValue, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        if (await ResolveAsync(databaseValue, error).ConfigureAwait(false) is not var (target, admin))
        {
            return 1;
        }

        return await RunAdminAsync(
            () => admin.CreateAsync(target.ConnectionString, cancellationToken),
            name => $"database '{name}' is ready.",
            output,
            error).ConfigureAwait(false);
    }

    /// <param name="databaseValue">The connection URL or string naming the database to drop.</param>
    /// <param name="yes">Whether <c>--yes</c> was passed, so the drop runs without asking.</param>
    /// <param name="input">Where the answer to the confirmation prompt is read from.</param>
    /// <param name="inputIsInteractive">Whether <paramref name="input"/> is a terminal someone can answer at.</param>
    /// <param name="output">Where the result is written.</param>
    /// <param name="error">
    /// Where the prompt, errors and a refusal are written: stderr, so the prompt stays visible when
    /// stdout is redirected.
    /// </param>
    /// <param name="cancellationToken">A token to cancel the drop.</param>
    public static async Task<int> DropAsync(
        string databaseValue,
        bool yes,
        TextReader input,
        bool inputIsInteractive,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        if (await ResolveAsync(databaseValue, error).ConfigureAwait(false) is not var (target, admin))
        {
            return 1;
        }

        if (!yes)
        {
            string description;
            try
            {
                description = ProviderServices.Describe(target);
            }
            catch (ArgumentException exception)
            {
                await error.WriteLineAsync($"error: {exception.Message}").ConfigureAwait(false);
                return 1;
            }

            if (!inputIsInteractive)
            {
                await error.WriteLineAsync(
                    $"error: refusing to drop {description} without confirmation, because input is not interactive. "
                    + "Pass --yes to drop it.").ConfigureAwait(false);
                return 1;
            }

            await error.WriteAsync($"Drop {description}? This cannot be undone. [y/N] ").ConfigureAwait(false);
            await error.FlushAsync(cancellationToken).ConfigureAwait(false);
            var answer = (await input.ReadLineAsync(cancellationToken).ConfigureAwait(false))?.Trim();
            if (!string.Equals(answer, "y", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(answer, "yes", StringComparison.OrdinalIgnoreCase))
            {
                await error.WriteLineAsync("database drop cancelled.").ConfigureAwait(false);
                return 1;
            }
        }

        return await RunAdminAsync(
            () => admin.DropAsync(target.ConnectionString, cancellationToken),
            name => $"database '{name}' is dropped.",
            output,
            error).ConfigureAwait(false);
    }

    private static async Task<(DatabaseTarget Target, IDatabaseAdmin Admin)?> ResolveAsync(
        string databaseValue, TextWriter error)
    {
        try
        {
            var target = DatabaseUrl.Resolve(databaseValue);
            return (target, ProviderServices.DatabaseAdmin(target.Provider));
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
        {
            await error.WriteLineAsync($"error: {exception.Message}").ConfigureAwait(false);
            return null;
        }
    }

    private static async Task<int> RunAdminAsync(
        Func<Task<string>> operation, Func<string, string> success, TextWriter output, TextWriter error)
    {
        try
        {
            var name = await operation().ConfigureAwait(false);
            await output.WriteLineAsync(success(name)).ConfigureAwait(false);
            return 0;
        }
        catch (Exception exception) when (exception is DbException or ArgumentException or IOException)
        {
            await error.WriteLineAsync($"error: {exception.Message}").ConfigureAwait(false);
            return 1;
        }
    }
}
