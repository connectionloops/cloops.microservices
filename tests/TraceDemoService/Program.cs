using System.Net;
using CLOOPS.microservices;
using Microsoft.AspNetCore.Hosting;

var app = new App();
app.builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
var run = app.RunAsync();
app.host!.Lifetime.ApplicationStarted.Register(() => 
    Console.WriteLine($"Ready at {app.host.Urls.First(url => url.StartsWith("http://127.0.0.1:"))}"));
await run;
