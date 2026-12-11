using System.Data;
using System.Data.Common;
using Microsoft.Data.Sqlite;

// A namespace of its own: no test that calls Dapper is inside it, so these never bind in its place.
namespace SqlBound.IntegrationTests.ClashSamples;

/// <summary>
/// Extension methods for <see cref="DapperNameClashTests"/> to scan: each name says whether the scan
/// must report it (<c>Clash</c>) or must not (<c>Fine</c>).
/// </summary>
public static class SampleExtensions
{
    public static int QueryClashOnDbConnection(this DbConnection receiver) => receiver.GetHashCode();

    public static int ExecuteClashOnIDbConnection(this IDbConnection receiver) => receiver.GetHashCode();

    public static int ExecuteScalarClashOnSqliteConnection(this SqliteConnection receiver) => receiver.GetHashCode();

    public static int ExecuteClashOnUnconstrainedGeneric<T>(this T receiver) => receiver is null ? 0 : receiver.GetHashCode();

    public static int QueryClashOnClassConstrainedGeneric<T>(this T receiver)
        where T : class => receiver.GetHashCode();

    public static int ExecuteScalarClashOnConnectionConstrainedGeneric<T>(this T receiver)
        where T : IDbConnection => receiver.GetHashCode();

    public static int ExecuteScalarClashOnIAsyncDisposable(this IAsyncDisposable receiver) => receiver.GetHashCode();

    public static int QueryClashOnObject(this object receiver) => receiver.GetHashCode();

    // ICloneable is implemented by the SQL Server, PostgreSQL and MySQL connections, but not by DbConnection.
    public static int ExecuteClashOnICloneable(this ICloneable receiver) => receiver.GetHashCode();

    public static int QueryFineOnString(this string receiver) => receiver.Length;

    public static int ExecuteFineOnStructConstrainedGeneric<T>(this T receiver)
        where T : struct => receiver.GetHashCode();

    public static int QueryFineOnStreamConstrainedGeneric<T>(this T receiver)
        where T : Stream => receiver.GetHashCode();

    public static int FetchFineOnDbConnection(this DbConnection receiver) => receiver.GetHashCode();

    public static int ExecuteFineNotAnExtension(DbConnection connection) => connection.GetHashCode();
}
