using System.Globalization;
using CLOOPS.microservices;
using Xunit;
using static cloops.microservices.sdk.Tests.DateTimeSamples;

namespace cloops.microservices.sdk.Tests;

/// <summary>
/// <see cref="DB.pars"/> must carry a <see cref="DateTime"/> into a <c>datetime2</c> column unchanged. Rounding is a
/// SQL Server behaviour, so these run against a real instance.
/// </summary>
public class DateTime2RoundTripTests
{
    /// <summary>
    /// The bug, end to end. A millisecond value that legacy <c>datetime</c> cannot represent goes
    /// into a <c>datetime2</c> column and comes back changed when the parameter type is left to
    /// SqlClient - even though nothing in the schema is a <c>datetime</c>.
    /// </summary>
    [SqlServerTheory]
    [InlineData(789, "2026-09-06T12:34:56.7900000")] // rounds up
    [InlineData(1, "2026-09-06T12:34:56.0000000")]   // rounds down, losing the millisecond entirely
    [InlineData(2, "2026-09-06T12:34:56.0033333")]   // rounds to a value no caller ever asked for
    [InlineData(999, "2026-09-06T12:34:57.0000000")] // rounds into the next second
    public void InferredDateTime_CorruptsMillisecondsOnTheWayIntoADateTime2Column(int millisecond, string corrupted)
    {
        var value = new DateTime(2026, 9, 6, 12, 34, 56, millisecond);

        using var table = Table("id INT IDENTITY PRIMARY KEY, v DATETIME2(7) NOT NULL");
        table.Execute($"INSERT INTO {table} (v) VALUES (@v)", Inferred("@v", value));

        var stored = (DateTime)table.Scalar($"SELECT v FROM {table}")!;

        Assert.NotEqual(value, stored);
        Assert.Equal(DateTime.Parse(corrupted, CultureInfo.InvariantCulture), stored);
    }

    /// <inheritdoc cref="InferredDateTime_CorruptsMillisecondsOnTheWayIntoADateTime2Column"/>
    [SqlServerTheory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(500)]
    [InlineData(789)]
    [InlineData(999)]
    public void pars_RoundTripsEveryMillisecondThroughADateTime2Column(int millisecond)
    {
        var value = new DateTime(2026, 9, 6, 12, 34, 56, millisecond);

        using var table = Table("id INT IDENTITY PRIMARY KEY, v DATETIME2(7) NOT NULL");
        table.Execute($"INSERT INTO {table} (v) VALUES (@v)", DB.pars(("@v", value)));

        Assert.Equal(value, (DateTime)table.Scalar($"SELECT v FROM {table}")!);
    }

    /// <summary>
    /// No scale is pinned on the parameter, so sub-millisecond ticks survive into a
    /// <c>datetime2(7)</c> column too.
    /// </summary>
    [SqlServerFact]
    public void pars_RoundTripsSubMillisecondTicks()
    {
        var value = new DateTime(637_000_000_000_000_001L);

        using var table = Table("id INT IDENTITY PRIMARY KEY, v DATETIME2(7) NOT NULL");
        table.Execute($"INSERT INTO {table} (v) VALUES (@v)", DB.pars(("@v", value)));

        Assert.Equal(value, (DateTime)table.Scalar($"SELECT v FROM {table}")!);
    }

    /// <summary>
    /// A <c>datetime2(3)</c> column still rounds the full-precision parameter down to milliseconds
    /// on assignment. Deciding precision is the column's job, not the parameter's - which is why no
    /// scale is set.
    /// </summary>
    [SqlServerFact]
    public void pars_LetsTheColumnDecideItsOwnPrecision()
    {
        using var table = Table("id INT IDENTITY PRIMARY KEY, v DATETIME2(3) NOT NULL");
        table.Execute($"INSERT INTO {table} (v) VALUES (@v)", DB.pars(("@v", new DateTime(637_000_000_000_000_001L))));

        Assert.Equal(new DateTime(637_000_000_000_000_000L), (DateTime)table.Scalar($"SELECT v FROM {table}")!);
    }
}
