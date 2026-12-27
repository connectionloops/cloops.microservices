using CLOOPS.microservices;

namespace SampleService.Services.Http;

public interface IWeatherApi;

public class WeatherApi(IHttpClientFactory factory) : BaseHttpService(factory), IWeatherApi;

public class PlainApi(IHttpClientFactory factory) : BaseHttpService(factory);

/// <summary>Does not inherit BaseHttpService, so nobody registers it.</summary>
public class ForgottenApi(IHttpClientFactory factory)
{
    public IHttpClientFactory Factory => factory;
}

public class TypedClient(HttpClient client)
{
    public HttpClient Client => client;
}

public record Forecast(string City);
