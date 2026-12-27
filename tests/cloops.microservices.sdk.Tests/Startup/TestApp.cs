using System.Net;
using System.Reflection;
using CLOOPS.microservices;
using Microsoft.AspNetCore.Hosting;
using Xunit;

namespace cloops.microservices.sdk.Tests.Startup;

/// <summary>Runs the real <see cref="App"/> for a given application assembly, without NATS and on a free port.</summary>
internal sealed class TestApp : IAsyncDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private Task run = Task.CompletedTask;

    public TestApp(Assembly application, params (string Name, string Value)[] environment)
    {
        var entryAssembly = Assembly.GetEntryAssembly();
        using var variables = new TestEnvironment();
        try
        {
            Assembly.SetEntryAssembly(application);
            foreach (var (name, value) in environment.Prepend(("REST_PORT", "0")).Prepend(("NATS_URL", "")))
            {
                variables.Set(name, value);
            }

            App = new App((_, _) => "");
            if (App.appSettings.EnableRestEndpoints)
            {
                // REST listens on every address, where another process may still own 127.0.0.1 with the same port.
                App.builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
            }
        }
        finally
        {
            Assembly.SetEntryAssembly(entryAssembly);
        }
    }

    public App App { get; }
    public IServiceProvider Services => App.host!.Services;
    public HttpClient Http { get; } = new() { Timeout = Timeout };

    public static Assembly SampleService => typeof(SampleService.Models.NotAService).Assembly;

    public async Task StartAsync()
    {
        run = App.RunAsync();
        var host = App.host!;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            host.Lifetime.ApplicationStarted.Register(started.SetResult);
        }
        catch (ObjectDisposedException)
        {
            await run; // startup already failed, and this says why
        }

        // The run task only wins this race by failing.
        await await Task.WhenAny(started.Task, run).WaitAsync(Timeout);
        if (App.appSettings.EnableRestEndpoints)
        {
            Http.BaseAddress = new Uri(host.Urls.First(url => url.StartsWith("http://127.0.0.1:")));
        }
    }

    public async Task StopAsync()
    {
        await App.host!.StopAsync().WaitAsync(Timeout);
        await run.WaitAsync(Timeout);
    }

    public async ValueTask DisposeAsync()
    {
        Http.Dispose();
        if (App.host is { } host)
        {
            if (!run.IsCompleted)
            {
                await StopAsync();
            }

            await host.DisposeAsync();
        }
    }
}
