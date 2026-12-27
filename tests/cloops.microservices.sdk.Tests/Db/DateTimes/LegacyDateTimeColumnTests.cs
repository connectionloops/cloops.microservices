using CLOOPS.microservices;
using Xunit;
using static cloops.microservices.sdk.Tests.DateTimeSamples;

namespace cloops.microservices.sdk.Tests;

/// <summary>What binding as <c>datetime2</c> changes, and does not change, for legacy <c>datetime</c> columns.</summary>
public class LegacyDateTimeColumnTests
{
    /// <summary>
    /// Widening the parameter to <c>datetime2</c> does not change what lands in a legacy
    /// <c>datetime</c> column: SQL Server rounds on assignment exactly as the client used to.
    /// </summary>
    [SqlServerTheory]
    [InlineData(789)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(999)]
    [InlineData(500)]
    public void LegacyDateTimeColumn_StoresTheSameValueEitherWay(int millisecond)
    {
        var value = new DateTime(2026, 9, 6, 12, 34, 56, millisecond);

        using var table = Table("id INT IDENTITY PRIMARY KEY, v DATETIME NOT NULL");

        table.Execute($"INSERT INTO {table} (v) VALUES (@v)", Inferred("@v", value));
        var withInferred = (DateTime)table.Scalar($"SELECT v FROM {table}")!;

        table.Execute($"DELETE FROM {table}");
        table.Execute($"INSERT INTO {table} (v) VALUES (@v)", DB.pars(("@v", value)));
        var withPars = (DateTime)table.Scalar($"SELECT v FROM {table}")!;

        Assert.Equal(withInferred, withPars);
    }

    /// <summary>
    /// Range comparisons against a legacy <c>datetime</c> column are unaffected when the bound is a
    /// value that column can hold - only whole multiples of 10 ms are, plus anything read back out
    /// of the column. That covers the bounds repositories use in practice: a stored cursor value, a
    /// day or hour boundary, a whole second.
    /// </summary>
    [SqlServerTheory]
    [InlineData(0)]
    [InlineData(10)]
    [InlineData(20)]
    public void LegacyDateTimeColumn_RangeComparisonWithABoundItCanHold_IsUnchanged(int millisecond)
    {
        using var table = Seeded("id INT NOT NULL PRIMARY KEY, v DATETIME NOT NULL, INDEX ix_v NONCLUSTERED (v, id)", 25);
        var bound = At(millisecond);

        Assert.Equal(
            table.Scalar($"SELECT COUNT(*) FROM {table} WHERE v < @v", Inferred("@v", bound)),
            table.Scalar($"SELECT COUNT(*) FROM {table} WHERE v < @v", DB.pars(("@v", bound))));
    }

    /// <summary>
    /// <b>Behaviour change, pinned deliberately (1 of 2).</b>
    ///
    /// <para>A range comparison against a legacy <c>datetime</c> column moves by up to 1.67 ms when
    /// the bound is a value that column cannot hold. The client used to snap the bound to the
    /// column's grid before sending it; a <c>datetime2</c> parameter keeps the caller's value and
    /// SQL Server widens the column for the comparison instead.</para>
    ///
    /// <para>Here the bound is .021: the old parameter asked the server for <c>&lt; .020</c> and got
    /// 19 rows, while the fixed parameter asks for what the caller actually wrote and gets the 22
    /// rows whose stored instant really is below .021. The new answer is the right one, but it is a
    /// different answer.</para>
    /// </summary>
    [SqlServerFact]
    public void LegacyDateTimeColumn_RangeComparisonWithABoundItCannotHold_MovesTheBoundary()
    {
        using var table = Seeded("id INT NOT NULL PRIMARY KEY, v DATETIME NOT NULL, INDEX ix_v NONCLUSTERED (v, id)", 25);
        var bound = At(21);

        Assert.Equal(19, table.Scalar($"SELECT COUNT(*) FROM {table} WHERE v < @v", Inferred("@v", bound)));
        Assert.Equal(22, table.Scalar($"SELECT COUNT(*) FROM {table} WHERE v < @v", DB.pars(("@v", bound))));
    }

    /// <summary>
    /// Equality against a legacy <c>datetime</c> column is unaffected when the value came out of
    /// that column - the round trip every repository actually does.
    /// </summary>
    [SqlServerFact]
    public void LegacyDateTimeColumn_EqualityOnAValueReadBackFromItIsUnchanged()
    {
        using var table = Seeded("id INT NOT NULL PRIMARY KEY, v DATETIME NOT NULL, INDEX ix_v NONCLUSTERED (v, id)", 25);
        var stored = (DateTime)table.Scalar($"SELECT v FROM {table} WHERE id = 21")!;

        Assert.Equal(
            table.Scalar($"SELECT COUNT(*) FROM {table} WHERE v = @v", Inferred("@v", stored)),
            table.Scalar($"SELECT COUNT(*) FROM {table} WHERE v = @v", DB.pars(("@v", stored))));
    }

    /// <summary>
    /// <b>Behaviour change, pinned deliberately (2 of 2) - the sharpest form of the one above.</b>
    ///
    /// <para>Equality against a legacy <c>datetime</c> column, using a CLR value that column cannot
    /// represent, used to match: the client rounded the parameter the same way the column had
    /// rounded the row on insert, and the two met in the middle. A <c>datetime2</c> parameter keeps
    /// its precision, the column is widened for the comparison instead, and .789 no longer equals
    /// .790.</para>
    ///
    /// <para>This is inherent - a parameter cannot both preserve the caller's value and match a
    /// value that was rounded away. A caller on a legacy <c>datetime</c> column that looks rows up
    /// by exact equality must round the value itself, or compare a range.</para>
    /// </summary>
    [SqlServerFact]
    public void LegacyDateTimeColumn_EqualityOnAValueTheColumnCannotHold_NoLongerMatches()
    {
        using var table = Table("id INT IDENTITY PRIMARY KEY, v DATETIME NOT NULL");
        table.Execute($"INSERT INTO {table} (v) VALUES (@v)", DB.pars(("@v", unroundable)));

        // The row went in as .790 - the column has no .789 to find.
        Assert.Equal(new DateTime(2026, 9, 6, 12, 34, 56, 790), (DateTime)table.Scalar($"SELECT v FROM {table}")!);

        Assert.Equal(1, table.Scalar($"SELECT COUNT(*) FROM {table} WHERE v = @v", Inferred("@v", unroundable)));
        Assert.Equal(0, table.Scalar($"SELECT COUNT(*) FROM {table} WHERE v = @v", DB.pars(("@v", unroundable))));

        // The way through: compare a range, or round the value to what the column can hold.
        Assert.Equal(1, table.Scalar(
            $"SELECT COUNT(*) FROM {table} WHERE v >= @from AND v < @to",
            DB.pars(("@from", unroundable.AddMilliseconds(-5)), ("@to", unroundable.AddMilliseconds(5)))));
    }
}
