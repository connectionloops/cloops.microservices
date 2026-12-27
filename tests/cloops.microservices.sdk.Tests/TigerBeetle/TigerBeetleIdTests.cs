using CLOOPS.microservices.Extensions;
using TigerBeetle;
using Xunit;

namespace cloops.microservices.sdk.Tests;

/// <summary>These IDs are stored in ledgers for good, so the exact bits are part of the contract.</summary>
public class TigerBeetleIdTests
{
    private const string Uuid = "00112233-4455-6677-8899-aabbccddeeff";
    private const string UuidBits = "00112233445566778899AABBCCDDEEFF";

    [Theory]
    [InlineData(Uuid, UuidBits)]
    [InlineData("{00112233-4455-6677-8899-AABBCCDDEEFF}", UuidBits)]
    [InlineData("abc", "61626300000000000000000000000003")]
    [InlineData("ABC", "41424300000000000000000000000003")]
    [InlineData("123456789012345", "3132333435363738393031323334350F")]
    [InlineData("é", "C3A90000000000000000000000000002")]
    public void StringIds_HaveAFixedLayout(string id, string bits)
    {
        Assert.Equal(bits, TigerBeetleClientExtensions.GetAccountId(id).ToString("X32"));
        Assert.Equal(bits, TigerBeetleClientExtensions.GetTransactionId(id).ToString("X32"));
    }

    [Theory]
    [InlineData(Uuid, 0x1234, "00112233445566778899AABBCCDD1234")]
    [InlineData("abc", 0, "61626300000000000000000000030000")]
    [InlineData("1234567890123", ushort.MaxValue, "313233343536373839303132330DFFFF")]
    public void SubTypes_TakeTheLast16Bits(string id, int subType, string bits) =>
        Assert.Equal(bits, TigerBeetleClientExtensions.GetAccountId(id, subType).ToString("X32"));

    [Fact]
    public void GuidOverloads_MatchTheirStringForm()
    {
        var id = Guid.Parse(Uuid);
        Assert.Equal(TigerBeetleClientExtensions.GetAccountId(Uuid), TigerBeetleClientExtensions.GetAccountId(id));
        Assert.Equal(TigerBeetleClientExtensions.GetAccountId(Uuid, 7), TigerBeetleClientExtensions.GetAccountId(id, 7));
        Assert.Equal(TigerBeetleClientExtensions.GetTransactionId(Uuid), TigerBeetleClientExtensions.GetTransactionId(id));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("1234567890123456")]
    [InlineData("éééééééé")] // 8 characters but 16 bytes
    [InlineData("00000000-0000-0000-0000-000000000000")]
    [InlineData("ffffffff-ffff-ffff-ffff-ffffffffffff")] // reserved by TigerBeetle
    public void UnusableIds_AreRejected(string id)
    {
        Assert.ThrowsAny<ArgumentException>(() => TigerBeetleClientExtensions.GetAccountId(id));
        Assert.ThrowsAny<ArgumentException>(() => TigerBeetleClientExtensions.GetTransactionId(id));
    }

    [Theory]
    [InlineData("", 1)]
    [InlineData("12345678901234", 1)]
    [InlineData("00000000-0000-0000-0000-000000000000", 1)]
    [InlineData("abc", -1)]
    [InlineData("abc", ushort.MaxValue + 1)]
    public void UnusableSubTypedIds_AreRejected(string id, int subType) =>
        Assert.ThrowsAny<ArgumentException>(() => TigerBeetleClientExtensions.GetAccountId(id, subType));

    [Fact]
    public void ClientExtensions_MatchTheStaticMethods()
    {
        using var client = new Client(0, "127.0.0.1:1"); // connects in the background, so no server is needed
        var id = Guid.Parse(Uuid);

        Assert.Equal(TigerBeetleClientExtensions.GetAccountId(id), client.GetAccountId(id));
        Assert.Equal(TigerBeetleClientExtensions.GetAccountId("abc"), client.GetAccountId("abc"));
        Assert.Equal(TigerBeetleClientExtensions.GetAccountId(id, 7), client.GetAccountId(id, 7));
        Assert.Equal(TigerBeetleClientExtensions.GetAccountId("abc", 7), client.GetAccountId("abc", 7));
        Assert.Equal(TigerBeetleClientExtensions.GetTransactionId(id), client.GetTransactionId(id));
        Assert.Equal(TigerBeetleClientExtensions.GetTransactionId("abc"), client.GetTransactionId("abc"));
    }
}
