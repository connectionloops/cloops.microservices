namespace CLOOPS.microservices;

/// <summary>Manticore refused a request or could not be reached.</summary>
public class ManticoreException : Exception
{
    /// <summary>Creates the exception.</summary>
    public ManticoreException(string message, bool rejected, Exception? inner = null) : base(message, inner)
        => Rejected = rejected;

    /// <summary>
    /// True when Manticore refused the request itself (bad SQL, unknown column), so a retry will fail again.
    /// False when it was unreachable, overloaded or too slow.
    /// </summary>
    public bool Rejected { get; }
}

/// <summary>Some documents of a replace were rejected.</summary>
public sealed class ManticoreBulkException : ManticoreException
{
    /// <summary>Creates the exception from a non-empty list of failures.</summary>
    public ManticoreBulkException(IReadOnlyList<ManticoreBulkFailure> failures, bool stoppedEarly)
        : base($"Manticore rejected {failures.Count} document(s). {(stoppedEarly ? "Stopped before all documents were tried. " : "")}First reason: {failures[0].Error}", rejected: true)
        => (Failures, StoppedEarly) = (failures, stoppedEarly);

    /// <summary>The rejected documents with their reasons.</summary>
    public IReadOnlyList<ManticoreBulkFailure> Failures { get; }

    /// <summary>True when there were too many rejections to go on, so other documents may not have been written either.</summary>
    public bool StoppedEarly { get; }
}

/// <summary>A document that Manticore rejected.</summary>
/// <param name="Document">The document that was passed in.</param>
/// <param name="Error">Manticore's reason.</param>
public sealed record ManticoreBulkFailure(object Document, string Error);
