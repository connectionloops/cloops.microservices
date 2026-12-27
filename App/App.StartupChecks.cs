using System.Reflection;
using CLOOPS.NATS;
using CLOOPS.NATS.Attributes;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace CLOOPS.microservices;

/// <content>Names the classes and methods that look as if they are used, but are not.</content>
public partial class App
{
    private const BindingFlags DeclaredMethods =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    /// <summary>Logs each consumer whose signature is wrong. Otherwise that only shows once every other consumer has stopped.</summary>
    private void LogInvalidConsumers()
    {
        foreach (var method in ResolveTargetAssembly().GetTypes().SelectMany(t => t.GetMethods(DeclaredMethods)))
        {
            if (method.GetCustomAttribute<NatsConsumerAttribute>(inherit: false) is not { } consumer)
            {
                continue;
            }

            try
            {
                _ = new NatsDynamicConsumer(consumer.Subject, method.DeclaringType!, method); // checks the signature
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            {
                Log.Error("❌ Consumer {Class}.{Method} for {Subject} does not start: {Reason}",
                    method.DeclaringType!.Name, method.Name, consumer.Subject, ex.Message);
            }
        }
    }

    /// <summary>Warns about classes in Services.Http that make HTTP calls, but that nobody registered.</summary>
    private void LogUnregisteredHttpServices()
    {
        var unregistered = GetTargetTypes()
            .Where(t => t.Namespace is { } ns && EndsWithSegment(ns, "Services.Http"))
            .Where(t => t.GetConstructors().SelectMany(c => c.GetParameters())
                .Any(p => p.ParameterType == typeof(IHttpClientFactory) || p.ParameterType == typeof(HttpClient)))
            .Where(t => !builder.Services.Any(s => s.ServiceType.IsAssignableFrom(t)));

        foreach (var type in unregistered)
        {
            Log.Warning("⚠️ {Class} is not registered: inherit BaseHttpService, or register it yourself", type.FullName);
        }
    }
}
