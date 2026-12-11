using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;

namespace SqlBound.UnitTests.Fakes;

internal sealed class FakeDbParameter : DbParameter
{
    private DbType _dbType;

    public override DbType DbType
    {
        get => _dbType;
        set
        {
            _dbType = value;
            DbTypeWasSet = true;
        }
    }

    /// <summary>Whether anything assigned <see cref="DbType"/>, so a test can tell "left to the provider" apart.</summary>
    public bool DbTypeWasSet { get; private set; }

    public override ParameterDirection Direction { get; set; } = ParameterDirection.Input;

    public override bool IsNullable { get; set; }

    [AllowNull]
    public override string ParameterName { get; set; } = string.Empty;

    public override int Size { get; set; }

    [AllowNull]
    public override string SourceColumn { get; set; } = string.Empty;

    public override bool SourceColumnNullMapping { get; set; }

    public override DataRowVersion SourceVersion { get; set; }

    public override object? Value { get; set; }

    public override void ResetDbType() => DbType = default;
}
