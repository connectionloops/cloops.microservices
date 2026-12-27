using CLOOPS.microservices;

namespace SampleService.Services.Http;

public interface IWeatherApi;

public class WeatherApi(IHttpClientFactory factory) : BaseHttpService(factory), IWeatherApi;

public class PlainApi(IHttpClientFactory factory) : BaseHttpService(factory);
