namespace SampleService.Controllers;

public interface IOrderHandler;

/// <summary>The interface name does not have to match the class name.</summary>
public class OrderController : IOrderHandler;

public class PlainController(Services.IGreeter greeter)
{
    public Services.IGreeter Greeter { get; } = greeter;
}
