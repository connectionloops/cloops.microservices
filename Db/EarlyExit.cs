using System.Data.Common;

namespace CLOOPS.microservices;

/// <summary>Ends a command whose reader the caller left before the last row.</summary>
internal static class EarlyExit
{
    // Long enough for a result that is already on its way, short next to what cancelling a slow query saves.
    private static readonly TimeSpan endOfResultGrace = TimeSpan.FromMilliseconds(50);

    /// <summary>Stops the command, or reads it to its end and returns true.</summary>
    internal static async Task<bool> StopOrDrainAsync(DbCommand command, DbDataReader reader, bool callerHasRow, CancellationToken cancellationToken)
    {
        // Closing an unfinished reader downloads every remaining row; cancelling makes the server stop. Not in a
        // transaction: PostgreSQL, and SQL Server with XACT_ABORT ON, would abort all of it.
        var cancelRequested = !callerHasRow && cancellationToken.IsCancellationRequested;
        if (command.Transaction == null && (cancelRequested || await CanStopAsync(command.CommandText, reader)))
        {
            command.Cancel();
            return false;
        }
        if (!callerHasRow)
        {
            return false; // an error is already on its way to the caller
        }

        // While closing a reader, SQL Server hides late errors and both drivers hide timeouts, so a write that fails
        // after its first row would look like a success. An error here replaces one thrown by the caller's own loop; an iterator cannot see that one.
        do
        {
            while (await reader.ReadAsync(CancellationToken.None)) { }
        }
        while (await reader.NextResultAsync(CancellationToken.None));
        return true;
    }

    /// <summary>
    /// Whether cancelling loses nothing but unread rows, and there are some. A cancelled write would be rolled back
    /// although the caller, who has its first row, believes it succeeded.
    /// </summary>
    private static async Task<bool> CanStopAsync(string query, DbDataReader reader)
    {
        if (!PureRead.IsMatch(query))
        {
            return false;
        }
        using var grace = new CancellationTokenSource(endOfResultGrace);
        try
        {
            return await reader.ReadAsync(grace.Token) || await reader.NextResultAsync(grace.Token);
        }
        catch
        {
            return true; // still busy, or already failed; the caller has stopped listening either way
        }
    }
}
