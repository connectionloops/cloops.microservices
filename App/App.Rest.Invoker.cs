using System.Linq.Expressions;
using System.Reflection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace CLOOPS.microservices;

public partial class App
{
    private static Func<IServiceProvider, HttpContext, ValueTask<object?>> CreateRestEndpointInvoker(Type endpointType, MethodInfo method)
    {
        var services = Expression.Parameter(typeof(IServiceProvider), "services");
        var context = Expression.Parameter(typeof(HttpContext), "context");
        var getRequiredService = typeof(ServiceProviderServiceExtensions)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(m =>
                m.Name == nameof(ServiceProviderServiceExtensions.GetRequiredService) &&
                m.IsGenericMethodDefinition &&
                m.GetParameters().Length == 1)
            .MakeGenericMethod(endpointType);

        var target = method.IsStatic ? null : Expression.Call(getRequiredService, services);
        var arguments = method.GetParameters()
            .Select(parameter =>
            {
                if (parameter.ParameterType == typeof(HttpContext))
                {
                    return context;
                }

                if (parameter.ParameterType == typeof(CancellationToken))
                {
                    return (Expression)Expression.Property(context, nameof(HttpContext.RequestAborted));
                }

                throw new InvalidOperationException($"Unsupported REST endpoint parameter type '{parameter.ParameterType.Name}'.");
            })
            .ToArray();

        var call = Expression.Call(target, method, arguments);
        var body = CreateRestEndpointInvokerBody(call, method.ReturnType);
        return Expression.Lambda<Func<IServiceProvider, HttpContext, ValueTask<object?>>>(body, services, context).Compile();
    }

    private static Expression CreateRestEndpointInvokerBody(MethodCallExpression call, Type returnType)
    {
        if (returnType == typeof(void))
        {
            return Expression.Block(
                call,
                Expression.Call(typeof(App).GetMethod(nameof(CompletedRestEndpointResult), BindingFlags.NonPublic | BindingFlags.Static)!));
        }

        if (returnType == typeof(Task))
        {
            return Expression.Call(
                typeof(App).GetMethod(nameof(AwaitRestEndpointTask), BindingFlags.NonPublic | BindingFlags.Static)!,
                call);
        }

        if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(Task<>))
        {
            return Expression.Call(
                typeof(App).GetMethod(nameof(AwaitRestEndpointTaskOfT), BindingFlags.NonPublic | BindingFlags.Static)!
                    .MakeGenericMethod(returnType.GetGenericArguments()[0]),
                call);
        }

        return Expression.Call(
            typeof(App).GetMethod(nameof(BoxRestEndpointResult), BindingFlags.NonPublic | BindingFlags.Static)!
                .MakeGenericMethod(returnType),
            call);
    }

    private static ValueTask<object?> CompletedRestEndpointResult()
    {
        return ValueTask.FromResult<object?>(null);
    }

    private static async ValueTask<object?> AwaitRestEndpointTask(Task task)
    {
        await task.ConfigureAwait(false);
        return null;
    }

    private static async ValueTask<object?> AwaitRestEndpointTaskOfT<T>(Task<T> task)
    {
        return await task.ConfigureAwait(false);
    }

    private static ValueTask<object?> BoxRestEndpointResult<T>(T value)
    {
        return ValueTask.FromResult<object?>(value);
    }

    private static async Task WriteRestEndpointResultAsync(HttpContext context, object? value)
    {
        switch (value)
        {
            case null:
                if (!HasOwnResponse(context.Response))
                {
                    context.Response.StatusCode = StatusCodes.Status204NoContent;
                }

                return;
            case IResult result:
                await result.ExecuteAsync(context).ConfigureAwait(false);
                return;
            case string text:
                await Results.Text(text).ExecuteAsync(context).ConfigureAwait(false);
                return;
            default:
                await Results.Json(value).ExecuteAsync(context).ConfigureAwait(false);
                return;
        }
    }

    /// <summary>True when the handler set a status or wrote a body itself.</summary>
    private static bool HasOwnResponse(HttpResponse response) =>
        response.HasStarted ||
        response.StatusCode != StatusCodes.Status200OK ||
        response.BodyWriter is { CanGetUnflushedBytes: true, UnflushedBytes: > 0 };
}
