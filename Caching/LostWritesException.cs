namespace CLOOPS.microservices;

/// <summary>A refresh hydrated its values, but Redis did not store all of them.</summary>
internal sealed class LostWritesException(string message, Exception? innerException = null)
    : InvalidOperationException(message, innerException);
