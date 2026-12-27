using CLOOPS.microservices;
using Moq;
using Xunit;

namespace cloops.microservices.sdk.Tests.Http;

public class BaseHttpServiceTests
{
    private readonly Mock<IHttpClientFactory> factory = new();

    public BaseHttpServiceTests() => factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient());

    [Fact]
    public void EveryCallGetsAFreshConfiguredClient_NamedAfterTheService()
    {
        var service = new Api(factory.Object);

        using HttpClient first = service.NewClient(), second = service.NewClient();

        Assert.NotSame(first, second);
        Assert.All([first, second], client => Assert.Equal(Api.BaseAddress, client.BaseAddress));
        factory.Verify(f => f.CreateClient(typeof(Api).FullName!), Times.Exactly(2));
    }

    [Fact]
    public void ClientName_CanBeOverridden()
    {
        using var client = new NamedApi(factory.Object).NewClient();
        factory.Verify(f => f.CreateClient("shared"), Times.Once);
    }

    private class Api(IHttpClientFactory factory) : BaseHttpService(factory)
    {
        public static readonly Uri BaseAddress = new("http://api.test/");
        public HttpClient NewClient() => CreateClient();
        protected override void ConfigureClient(HttpClient client) => client.BaseAddress = BaseAddress;
    }

    private sealed class NamedApi(IHttpClientFactory factory) : Api(factory)
    {
        protected override string ClientName => "shared";
    }
}
