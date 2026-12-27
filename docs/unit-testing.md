# Unit Testing

Your classes get everything through their constructor, so a test creates them with `new` and passes fakes. No NATS server, no database, no running app.

Neither `cloops.microservices` nor `cloops.nats` ships test helpers. This page has the small fakes you need, ready to copy. The samples use [xUnit](https://xunit.net), but any test framework works.

| You want to test | Do this |
| --- | --- |
| Business rules in a [service](#services) | `new` it with fakes |
| A [controller](#controllers) | Build a `NatsMsg<T>`, call the method, check the `NatsAck` |
| An [interceptor or exception handler](#interceptors-and-exception-handlers) | Build its context |
| An [HTTP service](#http-services) | Fake the HTTP handler |
| SQL, subjects, routes, registration | Run it [for real](#testing-the-real-thing). A fake proves nothing here |

## Services

Keep business rules in services that take and return plain objects. Then there is nothing special about the test:

```csharp
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using YourApp.Models;
using YourApp.Services;

namespace YourApp.Tests;

public class OrderServiceTests
{
    [Fact]
    public async Task LargeOrders_NeedApproval()
    {
        var service = new OrderService(new FakeOrderStore(), NullLogger<OrderService>.Instance);

        var order = await service.CreateAsync("customer-1", amount: 10_000, CancellationToken.None);

        Assert.Equal(OrderStatus.NeedsApproval, order.Status);
    }
}
```

`NullLogger<T>.Instance` is .NET's logger that does nothing. For settings, use `new AppSettings { MaxRetries = 1 }`: every property can be set there.

**Put NATS, SQL and HTTP behind small interfaces of your own**, such as `IOrderStore` with `SaveAsync(order)`. It is easier to fake than `ICloopsNatsClient` or `IDB`, and the test says what it means. An interface in the same namespace as its class is [registered for you](./services.md).

## Controllers

A `[NatsConsumer]` method is an ordinary method:

```csharp
using NATS.Client.Core;
using Xunit;
using YourApp.Controllers;
using YourApp.Models;

namespace YourApp.Tests;

public class OrderControllerTests
{
    [Fact]
    public async Task Get_RepliesWithTheOrder()
    {
        var controller = new OrderController(new FakeOrderStore(new Order { Id = "42" }));

        var ack = await controller.Get(Messages.Of(new GetOrder { Id = "42" }), CancellationToken.None);

        Assert.True(ack.IsAcknowledged);
        Assert.Equal("42", Assert.IsType<Order>(ack.Reply).Id);
    }
}

public static class Messages
{
    public static NatsMsg<T> Of<T>(T data, NatsHeaders? headers = null, string subject = "test") => new(
        subject: subject,
        replyTo: "reply",
        size: 0,
        headers: headers,
        data: data,
        connection: null!,
        flags: default);
}
```

`NatsAck` tells you what NATS would be told: `IsAcknowledged`, `ShouldRetryDelivery`, `Reply` and `Opts`.

A direct call skips what the SDK does around your method: [validation](./schema.md), [interceptors, exception handlers](./consumer-hooks.md) and retries. An exception simply reaches your test, so use `Assert.ThrowsAsync`. To test the rules on a message, call its `Validate()`.

## Interceptors and exception handlers

Both contexts have public constructors:

```csharp
using CLOOPS.NATS;
using NATS.Client.Core;
using Xunit;
using YourApp.Controllers;
using YourApp.Hooks;
using YourApp.Models;

namespace YourApp.Tests;

public class HookTests
{
    [Fact]
    public async Task MissingTenant_IsRejected()
    {
        var context = new NatsConsumerInterceptorContext(
            matchedSubject: "orders.get",
            payloadType: typeof(GetOrder),
            handlerType: typeof(OrderController),
            handlerMethod: typeof(OrderController).GetMethod(nameof(OrderController.Get))!,
            message: Messages.Of(new GetOrder { Id = "42" }),
            rawData: null);

        var result = await new TenantInterceptor().InterceptAsync(context);

        Assert.False(result.ShouldContinue);
    }

    [Fact]
    public async Task ArgumentException_BecomesAnErrorReply()
    {
        var context = new NatsConsumerExceptionContext(
            matchedSubject: "orders.get",
            payloadType: typeof(GetOrder),
            handlerType: typeof(OrderController),
            handlerMethod: typeof(OrderController).GetMethod(nameof(OrderController.Get))!,
            message: Messages.Of(new GetOrder { Id = "" }),
            exception: new ArgumentException("Id is required"),
            rawData: null);

        var ack = await new DomainExceptionHandler().HandleExceptionAsync(context);

        Assert.NotNull(ack);
        Assert.False(ack.ShouldRetryDelivery);
    }
}
```

`message` must be a `NatsMsg<T>` of exactly `payloadType`.

## HTTP services

Give the [HTTP service](./api.calls.md) a factory whose client answers from your code:

```csharp
using System.Net;
using System.Net.Http.Json;
using Xunit;
using YourApp.Services;
using YourApp.Services.Http;

namespace YourApp.Tests;

public class PaymentsApiTests
{
    [Fact]
    public async Task UnknownPayment_IsNull()
    {
        var http = new FakeHttp(_ => new HttpResponseMessage(HttpStatusCode.NotFound));

        var payment = await new PaymentsApi(http, new AppSettings()).GetAsync("p1", CancellationToken.None);

        Assert.Null(payment);
        Assert.Equal("/v1/payments/p1", http.Requests.Single().RequestUri!.AbsolutePath);
    }

    [Fact]
    public async Task Payment_IsRead()
    {
        var http = new FakeHttp(_ => new HttpResponseMessage { Content = JsonContent.Create(new { id = "p1", status = "paid", amount = 5 }) });

        var payment = await new PaymentsApi(http, new AppSettings()).GetAsync("p1", CancellationToken.None);

        Assert.Equal("paid", payment!.Status);
    }
}

public sealed class FakeHttp(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler, IHttpClientFactory
{
    public List<HttpRequestMessage> Requests { get; } = [];

    public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Requests.Add(request);
        return Task.FromResult(answer(request));
    }
}
```

To test how your code handles a timeout, let the answer throw `new TaskCanceledException("timeout", new TimeoutException())`. What you set with `AddHttpClient(...)` in `Program.cs` does not apply here.

## Fakes for SDK interfaces

```csharp
using CLOOPS.microservices;

namespace YourApp.Tests;

/// <summary>Flags that are on are listed; Get returns the default unless a value is set.</summary>
public sealed class FakeFlags(params string[] on) : IFeatureFlags
{
    public Dictionary<string, object> Values { get; } = [];

    public bool IsOn(string key, object? attributes = null) => on.Contains(key);

    public T Get<T>(string key, T defaultValue, object? attributes = null) =>
        Values.TryGetValue(key, out var value) ? (T)value : defaultValue;
}

/// <summary>Keeps jobs until the test runs them.</summary>
public sealed class FakeQueue : IBackgroundQueue
{
    public List<(string Queue, Func<CancellationToken, Task> Job)> Jobs { get; } = [];

    public ValueTask EnqueueAsync(string queue, Func<CancellationToken, Task> job, CancellationToken ct = default)
    {
        Jobs.Add((queue, job));
        return ValueTask.CompletedTask;
    }

    public bool TryEnqueue(string queue, Func<CancellationToken, Task> job)
    {
        Jobs.Add((queue, job));
        return true;
    }

    public async Task RunAllAsync()
    {
        foreach (var (_, job) in Jobs)
        {
            await job(CancellationToken.None);
        }
    }
}
```

`IDB` and `ICloopsNatsClient` have many members, so use a mocking library such as [Moq](https://github.com/devlooped/moq) if you cannot hide them behind your own interface:

```csharp
using System.Data.Common;
using CLOOPS.microservices;
using Moq;
using Xunit;
using YourApp.Services;

namespace YourApp.Tests;

public class OrderCounterTests
{
    [Fact]
    public async Task CountsOpenOrders()
    {
        var db = new Mock<IDB>();
        db.Setup(d => d.ExecuteScalarAsync<int>(
                It.IsAny<string>(), It.IsAny<DbParameter[]?>(), It.IsAny<Action<string>?>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(3);

        Assert.Equal(3, await new OrderCounter(db.Object).CountOpenAsync(CancellationToken.None));
    }
}
```

Every optional parameter must appear in the setup. The array type is `DbParameter[]`, for SQL Server too.

## Background jobs

`RunAsync` of a [cron job](./background-jobs.md) is `protected`, and the job's clock cannot be replaced. So keep the job to one line that calls a service, and test the service. You don't need to test that the schedule fires.

## Testing the real thing

A fake cannot tell you that a query is valid, that a class is registered or that two services use the same subject. For that, start the whole app against real servers:

```csharp
using System.Reflection;
using CLOOPS.microservices;
using CLOOPS.NATS;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using YourApp.Controllers;
using YourApp.Models;
using YourApp.Services;

namespace YourApp.Tests;

public class OrdersAppTests
{
    [Fact]
    public async Task OrdersGet_Answers()
    {
        // The SDK looks for your classes in the entry assembly, which is the test runner here.
        Assembly.SetEntryAssembly(typeof(OrderController).Assembly);
        Environment.SetEnvironmentVariable("NATS_URL", "nats://localhost:4222");
        Environment.SetEnvironmentVariable("ENABLE_NATS_CONSUMERS", "True");
        Environment.SetEnvironmentVariable("REST_PORT", "0"); // any free port

        var app = new App();
        app.builder.Services.AddSingleton<IOrderStore>(new FakeOrderStore(new Order { Id = "42" })); // replaces the real one
        var run = app.RunAsync();
        try
        {
            var nats = app.host!.Services.GetRequiredService<ICloopsNatsClient>();
            var order = await RequestWhenReadyAsync(nats, new GetOrder { Id = "42" });
            Assert.Equal("42", order.Id);
        }
        finally
        {
            app.host!.Lifetime.StopApplication();
            await run;
        }
    }

    // Consumers subscribe shortly after the app has started.
    private static async Task<Order> RequestWhenReadyAsync(ICloopsNatsClient nats, GetOrder request)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            try
            {
                var reply = await nats.RequestAsync<GetOrder, Order>("orders.get", request, cancellationToken: limit.Token);
                reply.EnsureSuccess();
                return reply.Data!;
            }
            catch (NATS.Client.Core.NatsNoRespondersException)
            {
                await Task.Delay(100, limit.Token);
            }
        }
    }
}
```

- Settings and the entry assembly belong to the whole process. Put such tests in one xUnit collection, so they don't run at the same time.
- Start NATS and the database in containers, for example with [Testcontainers](https://dotnet.testcontainers.org), so every run begins empty.
- With REST on port 0, `app.host.Urls` has the real address once the app has started.
- An app without NATS needs `NATS_URL` set to an empty string.

To call a running service from the terminal, see [Testing by hand](./testing.md).

## Troubleshooting

| Symptom | Cause | Fix |
| --- | --- | --- |
| The app starts in a test, but finds none of your classes | The entry assembly is the test runner | Call `Assembly.SetEntryAssembly` before `new App()` |
| A mock of `IDB` returns `null` or `0` | The setup has `SqlParameter[]`, or misses a parameter | Use `It.IsAny<DbParameter[]?>()` |
| `MethodAccessException` or `CS0122` on an SDK class | It is internal | Test through its interface |

---

[Back to documentation index](./README.md)
