using System.Reflection;
using System.Reflection.Emit;
using CLOOPS.microservices;

namespace cloops.microservices.sdk.Tests.Startup;

/// <summary>Builds application assemblies in memory, for mistakes that stop startup and so cannot live in SampleService.</summary>
internal static class GeneratedApp
{
    public static Assembly Empty() => Define(_ => { });

    /// <summary>An application with one REST class that has one method per path. They answer "matched".</summary>
    public static Assembly WithEndpoints(Type returnType, Type[] parameters, params string[] paths) => Define(type =>
    {
        var attribute = typeof(RestEndpointAttribute).GetConstructors().Single();
        foreach (var path in paths)
        {
            var method = type.DefineMethod("Handle", MethodAttributes.Public, returnType, parameters);
            method.SetCustomAttribute(new CustomAttributeBuilder(attribute, [RestHttpMethod.Get, path, RestAuth.Public]));
            var body = method.GetILGenerator();
            body.Emit(OpCodes.Ldstr, "matched");
            body.Emit(OpCodes.Ret);
        }
    });

    private static Assembly Define(Action<TypeBuilder> addMembers)
    {
        var name = $"Generated{Guid.NewGuid():N}";
        var type = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName(name), AssemblyBuilderAccess.Run)
            .DefineDynamicModule(name)
            .DefineType($"{name}.Rest.Endpoints", TypeAttributes.Public);
        addMembers(type);
        return type.CreateType().Assembly;
    }
}
