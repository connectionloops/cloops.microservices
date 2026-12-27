namespace cloops.microservices.sdk.Tests;

/// <summary>Sets environment variables and puts the old values back.</summary>
internal sealed class TestEnvironment : IDisposable
{
    private readonly Dictionary<string, string?> original = [];

    internal void Set(string name, string value)
    {
        original.TryAdd(name, Environment.GetEnvironmentVariable(name));
        Environment.SetEnvironmentVariable(name, value);
    }

    public void Dispose()
    {
        foreach (var (name, value) in original)
        {
            Environment.SetEnvironmentVariable(name, value);
        }
    }
}
