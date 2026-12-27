using CLOOPS.microservices;
using Npgsql;
using Xunit;

namespace cloops.microservices.sdk.Tests;

/// <summary>Which database a connection string selects, and how a PostgreSQL URI is converted.</summary>
public class DbBackendSelectionTests
{
    [Theory]
    [InlineData("postgres://u:p@h/db")]
    [InlineData("POSTGRESQL://u:p@h/db")]
    [InlineData("Host=h;Database=db;Username=u;Password=p")]
    [InlineData("host=h;database=db")]
    [InlineData("Server=h;Port=5432;User Id=u;Database=db")]
    [InlineData("Server=h;Username=u;Password=p")]
    public void SelectsPostgres(string connectionString) =>
        Assert.IsType<PostgresBackend>(DbBackend.For(connectionString));

    [Theory]
    [InlineData("Server=h;Database=db;User Id=sa;Password=p")]
    [InlineData("Data Source=tcp:h,1433;Initial Catalog=db;Integrated Security=True")]
    [InlineData("Server=h;User Id=sa;Password=\"Host=postgres://x;Port=1\"")] // only inside the password
    public void SelectsSqlServer(string connectionString)
    {
        Assert.IsType<SqlServerBackend>(DbBackend.For(connectionString));
        Assert.Equal(connectionString, new DB(connectionString).cnstr);
    }

    [Theory]
    [InlineData("Host=h;Data Source=other", "Invalid PostgreSQL connection string")]
    [InlineData("postgres://", "Invalid PostgreSQL connection string")]
    [InlineData("Server=h;Databse=db", "Invalid SQL Server connection string")]
    [InlineData("not a connection string", "Invalid SQL Server connection string")]
    public void RejectsAnInvalidConnectionString(string connectionString, string expected) =>
        Assert.StartsWith(expected, Assert.Throws<ArgumentException>(() => new DB(connectionString)).Message);

    [Fact]
    public void RejectsAnotherDatabasesUri_WithoutLeakingItsPassword()
    {
        var message = Assert.Throws<ArgumentException>(() => new DB("mysql://root:s3cret@h/db?a=b")).Message;

        Assert.Contains("mysql://", message);
        Assert.DoesNotContain("s3cret", message);
    }

    [Theory]
    [InlineData("postgres://u:s3cret/part@h/db")]
    [InlineData("postgres://u:123/s3cret@h/db")] // would otherwise connect to host "u"
    [InlineData("postgres://u:123?s3cret@h/db")]
    [InlineData("postgres://u:s3cret?a=part@h/db")]
    [InlineData("postgres://u:p@s3cret@h/db")]
    [InlineData("Host=h;Username=u;Password=ab;s3cret=part")]
    [InlineData("Host=h;Username=u;Password=ab;s3cret")]
    [InlineData("Server=h;User Id=u;Password=ab;s3cret=part")]
    public void RejectsAnUnescapedPassword_WithoutRepeatingAnyOfIt(string connectionString)
    {
        var error = Assert.Throws<ArgumentException>(() => new DB(connectionString)).ToString();

        Assert.Contains("CNSTR", error);
        Assert.DoesNotContain("s3cret", error);
    }

    [Fact]
    public void ConvertsEveryPartOfAUri()
    {
        var settings = Parse("postgres://my%40user:p%3Aa%2Fs%3Bs@db.example.com:6543/my%20db?sslmode=verify-full&application_name=svc&connect_timeout=7&channel_binding=require&Maximum%20Pool%20Size=9");

        Assert.Equal("my@user", settings.Username);
        Assert.Equal("p:a/s;s", settings.Password);
        Assert.Equal("db.example.com", settings.Host);
        Assert.Equal(6543, settings.Port);
        Assert.Equal("my db", settings.Database);
        Assert.Equal(SslMode.VerifyFull, settings.SslMode);
        Assert.Equal("svc", settings.ApplicationName);
        Assert.Equal(7, settings.Timeout);
        Assert.Equal(ChannelBinding.Require, settings.ChannelBinding);
        Assert.Equal(9, settings.MaxPoolSize);
    }

    [Theory]
    [InlineData("postgres://h", "h", 5432)]
    [InlineData("postgres://u@h/", "h", 5432)]
    [InlineData("postgres://[::1]:6000/db", "::1", 6000)]
    [InlineData("postgres://a:1,b:2/db", "a:1,b:2", 5432)]
    public void ConvertsHosts(string uri, string host, int port)
    {
        var settings = Parse(uri);

        Assert.Equal(host, settings.Host);
        Assert.Equal(port, settings.Port);
    }

    [Fact]
    public void Postgres_UsesAUtcSession_UnlessConfigured()
    {
        Assert.Equal("UTC", Parse("postgres://h/db").Timezone);
        Assert.Equal("Asia/Kolkata", Parse("postgres://h/db?timezone=Asia/Kolkata").Timezone);
    }

    private static NpgsqlConnectionStringBuilder Parse(string uri) => new(new DB(uri).cnstr);
}
