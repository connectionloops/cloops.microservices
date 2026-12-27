using System.Buffers;
using CLOOPS.microservices;
using Microsoft.AspNetCore.Http;
using SampleService.Services;

namespace SampleService.Rest;

public record Item(int Id, string DisplayName);

public interface ISampleEndpoints;

public class SampleEndpoints(IGreeter greeter) : ISampleEndpoints
{
    public TaskCompletionSource Waiting { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Aborted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public int SecretCalls { get; private set; }

    [RestEndpoint(RestHttpMethod.Get, "/text", RestAuth.Public)]
    public string Text() => greeter.Greet("rest");

    [RestEndpoint(RestHttpMethod.Get, "/task-text", RestAuth.Public)]
    public Task<string> TaskText() => Task.FromResult("later");

    [RestEndpoint(RestHttpMethod.Get, "/object", RestAuth.Public)]
    public object Object() => new Item(1, "one");

    [RestEndpoint(RestHttpMethod.Get, "/task-item", RestAuth.Public)]
    public async Task<Item> TaskItem(CancellationToken ct)
    {
        await Task.Delay(1, ct);
        return new Item(2, "two");
    }

    [RestEndpoint(RestHttpMethod.Get, "/result", RestAuth.Public)]
    public IResult Result() => Results.Accepted(value: "queued");

    [RestEndpoint(RestHttpMethod.Get, "/task-result", RestAuth.Public)]
    public Task<IResult> TaskResult() => Task.FromResult(Results.Conflict());

    [RestEndpoint(RestHttpMethod.Get, "/void", RestAuth.Public)]
    public void Void() { }

    [RestEndpoint(RestHttpMethod.Get, "/task", RestAuth.Public)]
    public async Task NoValue() => await Task.Yield();

    [RestEndpoint(RestHttpMethod.Get, "/null", RestAuth.Public)]
    public string? Null() => null;

    [RestEndpoint(RestHttpMethod.Get, "/throws", RestAuth.Public)]
    public void Throws() => throw new InvalidOperationException("boom");

    [RestEndpoint(RestHttpMethod.Get, "/items/{id:int}", RestAuth.Public)]
    public string RouteValue(HttpContext context) => $"{context.Request.RouteValues["id"]}";

    [RestEndpoint(RestHttpMethod.Post, "/echo", RestAuth.Public)]
    public async Task<Item?> Echo(HttpContext context, CancellationToken ct) => await context.Request.ReadFromJsonAsync<Item>(ct);

    [RestEndpoint(RestHttpMethod.Delete, "/verb", RestAuth.Public)]
    [RestEndpoint(RestHttpMethod.Get, "/verb", RestAuth.Public)]
    [RestEndpoint(RestHttpMethod.Head, "/verb", RestAuth.Public)]
    [RestEndpoint(RestHttpMethod.Options, "/verb", RestAuth.Public)]
    [RestEndpoint(RestHttpMethod.Patch, "/verb", RestAuth.Public)]
    [RestEndpoint(RestHttpMethod.Put, "/verb", RestAuth.Public)]
    public void Verb(HttpContext context) => context.Response.Headers["X-Verb"] = context.Request.Method;

    [RestEndpoint(RestHttpMethod.Get, "/secret", RestAuth.Required)]
    public string Secret() => $"call {++SecretCalls}";

    [RestEndpoint(RestHttpMethod.Get, "/static", RestAuth.Public)]
    public static string Static() => "static";

    [RestEndpoint(RestHttpMethod.Get, "/void-status", RestAuth.Public)]
    public void OwnStatus(HttpContext context) => context.Response.StatusCode = StatusCodes.Status202Accepted;

    [RestEndpoint(RestHttpMethod.Get, "/task-body", RestAuth.Public)]
    public Task OwnBody(HttpContext context, CancellationToken ct) => context.Response.WriteAsync("own body", ct);

    [RestEndpoint(RestHttpMethod.Get, "/unflushed-body", RestAuth.Public)]
    public void OwnUnflushedBody(HttpContext context) => context.Response.BodyWriter.Write("not flushed"u8);

    [RestEndpoint(RestHttpMethod.Get, "/wait", RestAuth.Public)]
    public async Task WaitForDisconnect(CancellationToken ct)
    {
        using var onAbort = ct.Register(() => Aborted.TrySetResult());
        Waiting.TrySetResult();
        await Task.Delay(Timeout.Infinite, ct);
    }
}
