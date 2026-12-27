using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace CLOOPS.microservices;

public partial class App
{
    /// <summary>
    /// Stores all the types in the assembly for faster startup.
    /// </summary>
    private Type[]? cachedTargetTypes;

    private readonly HashSet<string> skippedNamespaces = [];

    /// <summary>
    /// Finds the interface to register a type behind: I{TypeName}, or else the first one that starts with "I", in the type's namespace.
    /// When I{TypeName} is not the first one, the first one stays resolvable too, as it was before I{TypeName} was preferred.
    /// </summary>
    /// <param name="type">The concrete type to find an interface for</param>
    /// <returns>The interface type if found, null otherwise</returns>
    private Type? FindInterface(Type type)
    {
        if (string.IsNullOrEmpty(type.Namespace))
        {
            return null;
        }

        var candidates = type.GetInterfaces()
            .Where(i => i.Name.StartsWith("I", StringComparison.Ordinal) && i.Namespace == type.Namespace)
            .ToArray();
        var first = candidates.FirstOrDefault();
        var preferred = candidates.FirstOrDefault(i => i.Name == $"I{type.Name}") ?? first;
        if (preferred != first)
        {
            builder.Services.AddSingleton(first!, sp => sp.GetServices(preferred!).First(type.IsInstanceOfType)!);
        }

        return preferred;
    }

    /// <summary>True for "Acme.Rest" but not for "Acme.Forest", when the suffix is "Rest".</summary>
    private bool EndsWithSegment(string typeNamespace, string suffix)
    {
        if (!typeNamespace.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (typeNamespace.Length == suffix.Length || typeNamespace[^(suffix.Length + 1)] == '.')
        {
            return true;
        }

        // Before 2.0 these were registered, so say why they no longer are.
        if (skippedNamespaces.Add(typeNamespace))
        {
            Log.Warning("⚠️ Classes in {Namespace} are not registered: the namespace must end with .{Suffix}", typeNamespace, suffix);
        }

        return false;
    }

    private Type[] GetTargetTypes()
    {
        if (cachedTargetTypes != null)
        {
            return cachedTargetTypes;
        }

        var targetAssembly = ResolveTargetAssembly();
        cachedTargetTypes = targetAssembly
            .GetTypes()
            .Where(t => t.IsClass && !t.IsAbstract && !t.IsNested)
            .Where(t => !t.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false))
            .ToArray();

        return cachedTargetTypes;
    }

    private Assembly ResolveTargetAssembly()
    {
        var targetAssembly = AppDomain.CurrentDomain.GetAssemblies()
            .FirstOrDefault(a =>
                string.Equals(
                    a.GetName().Name,
                    appSettings.AssemblyName,
                    StringComparison.OrdinalIgnoreCase))
            ?? Assembly.GetEntryAssembly()
            ?? Assembly.GetExecutingAssembly();

        if (targetAssembly == null)
        {
            Log.Error("❌ No assembly found for registration");
            throw new Exception("No assembly found for registration.");
        }
        return targetAssembly;
    }
}
