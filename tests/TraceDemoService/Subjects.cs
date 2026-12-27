namespace TraceDemoService;

internal static class Subjects
{
    // One subject per target framework: test runs for both share a NATS server and may overlap.
#if NET11_0_OR_GREATER
    internal const string Greet = "trace.demo.net11.greet";
#else
    internal const string Greet = "trace.demo.net10.greet";
#endif
}
