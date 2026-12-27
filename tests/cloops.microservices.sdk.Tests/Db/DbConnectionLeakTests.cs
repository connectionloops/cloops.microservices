using CLOOPS.microservices;
using Xunit;

namespace cloops.microservices.sdk.Tests;

/// <summary>A transaction that fails to start must give its connection back.</summary>
public class DbConnectionLeakTests
{
    [Fact]
    public async Task FailedBegin_DisposesTheConnection()
    {
        var connection = new FakeConnection();

        await Assert.ThrowsAsync<InvalidOperationException>(() => new DB(new FakeBackend(connection)).BeginTransactionAsync());

        Assert.True(connection.WasDisposed);
    }
}
