namespace SampleService.Services
{
    public interface IGreeter
    {
        string Greet(string name);
    }

    /// <summary>IDisposable is from another namespace, so it must not be picked as the service's interface.</summary>
    public sealed class Greeter : IDisposable, IGreeter
    {
        public string Greet(string name) => $"hello {name}";
        public void Dispose() { }
    }

    public interface IRepository;

    public abstract class Repository : IRepository;

    public interface IOrderRepository;

    /// <summary>Its base class's interface comes first, but IOrderRepository is the one it is named after.</summary>
    public class OrderRepository : Repository, IOrderRepository;

    public interface IPlacedApi;

    /// <summary>An HTTP service, but in the namespace of plain services.</summary>
    public class PlacedApi(IHttpClientFactory factory) : CLOOPS.microservices.BaseHttpService(factory), IPlacedApi;

    public class PlainService
    {
        public class Nested;
    }

    public abstract class AbstractService;
}

namespace SampleService.Orders.services
{
    public class LowerCaseNamespaceService;
}

namespace SampleService.Forest
{
    public class NotRest;
}

namespace SampleService.WebServices
{
    public class NotInAServicesNamespace;
}

namespace SampleService.Models
{
    public class NotAService;
}
