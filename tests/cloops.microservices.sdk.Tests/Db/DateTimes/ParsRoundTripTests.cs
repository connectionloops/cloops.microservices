using System.Data;
using System.Globalization;
using CLOOPS.microservices;
using Xunit;
using static cloops.microservices.sdk.Tests.DateTimeSamples;

namespace cloops.microservices.sdk.Tests;

/// <summary>Round trips of the other types <see cref="DB.pars"/> binds, plus boundaries and nulls.</summary>
public class ParsRoundTripTests
{
    /// <summary>
    /// <see cref="DateTimeOffset"/> never had the analogous problem - SqlClient already infers
    /// <see cref="SqlDbType.DateTimeOffset"/>, which is full precision and carries the offset - so
    /// it was left alone.
    /// </summary>
    [SqlServerFact]
    public void DateTimeOffset_RoundTripsAtFullPrecisionIncludingItsOffset()
    {
        using var table = Table("id INT IDENTITY PRIMARY KEY, v DATETIMEOFFSET(7) NOT NULL");

        foreach (var value in new[]
                 {
                     new DateTimeOffset(2026, 9, 6, 12, 34, 56, 789, TimeSpan.FromHours(5.5)),
                     new DateTimeOffset(new DateTime(637_000_000_000_000_001L), TimeSpan.Zero),
                     DateTimeOffset.MinValue,
                     DateTimeOffset.MaxValue,
                 })
        {
            table.Execute($"DELETE FROM {table}");
            table.Execute($"INSERT INTO {table} (v) VALUES (@v)", DB.pars(("@v", value)));

            var stored = (DateTimeOffset)table.Scalar($"SELECT v FROM {table}")!;
            Assert.Equal(value, stored);
            Assert.Equal(value.Offset, stored.Offset);
        }
    }

    /// <summary>
    /// The classic companion bug: a <c>decimal</c> parameter left with precision and scale 0. It is
    /// not one here - SqlClient derives both from the value - so nothing was changed. This pins it.
    /// </summary>
    [SqlServerTheory]
    [InlineData("0.12345678901234567890")]
    [InlineData("1.0000000000000000001")]
    [InlineData("123.456")]
    [InlineData("-1.005")]
    [InlineData("1234567890123456.789")]
    public void Decimal_RoundTripsWithoutTruncation(string literal)
    {
        var value = decimal.Parse(literal, CultureInfo.InvariantCulture);

        using var table = Table("id INT IDENTITY PRIMARY KEY, v DECIMAL(38, 20) NOT NULL");
        table.Execute($"INSERT INTO {table} (v) VALUES (@v)", DB.pars(("@v", value)));

        Assert.Equal(value, (decimal)table.Scalar($"SELECT v FROM {table}")!);
    }

    /// <summary>
    /// <c>default(DateTime)</c> and <see cref="DateTime.MinValue"/> are outside legacy
    /// <c>datetime</c>'s range, so they used to throw <c>SqlTypeException</c> before the value ever
    /// reached the server. They now store as themselves - a second, smaller behaviour change: an
    /// unset timestamp that used to fail loudly is now written as year 0001.
    /// </summary>
    [SqlServerFact]
    public void BoundaryValues_ThatLegacyDateTimeCouldNotCarry_NowRoundTrip()
    {
        using var table = Table("id INT IDENTITY PRIMARY KEY, v DATETIME2(7) NOT NULL");

        foreach (var value in new[] { default, DateTime.MinValue, DateTime.MaxValue, new DateTime(1753, 1, 1) })
        {
            table.Execute($"DELETE FROM {table}");
            table.Execute($"INSERT INTO {table} (v) VALUES (@v)", DB.pars(("@v", value)));

            Assert.Equal(value, (DateTime)table.Scalar($"SELECT v FROM {table}")!);
        }

        table.Execute($"DELETE FROM {table}");
        Assert.Throws<System.Data.SqlTypes.SqlTypeException>(
            () => table.Execute($"INSERT INTO {table} (v) VALUES (@v)", Inferred("@v", DateTime.MinValue)));
    }

    /// <summary>
    /// A null value is still bound as <see cref="DBNull"/> with the type SqlClient picks - there is
    /// no CLR type to widen - and still writes NULL to a timestamp column of either flavour.
    /// </summary>
    [SqlServerFact]
    public void Null_StillWritesNullToBothColumnTypes()
    {
        using var table = Table("id INT IDENTITY PRIMARY KEY, v DATETIME2(3) NULL, w DATETIME NULL");
        table.Execute($"INSERT INTO {table} (v, w) VALUES (@v, @v)", DB.pars(("@v", null)));

        Assert.Equal(1, table.Scalar($"SELECT COUNT(*) FROM {table} WHERE v IS NULL AND w IS NULL"));
    }

    /// <summary>A null and a value in the same call do not interfere with each other.</summary>
    [SqlServerFact]
    public void Null_AlongsideADateTimeInTheSameCall()
    {
        using var table = Table("id INT IDENTITY PRIMARY KEY, v DATETIME2(7) NULL, w DATETIME2(7) NULL");
        table.Execute($"INSERT INTO {table} (v, w) VALUES (@v, @w)", DB.pars(("@v", null), ("@w", unroundable)));

        Assert.Equal(1, table.Scalar($"SELECT COUNT(*) FROM {table} WHERE v IS NULL"));
        Assert.Equal(unroundable, (DateTime)table.Scalar($"SELECT w FROM {table}")!);
    }
}
