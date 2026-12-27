using CLOOPS.NATS;

namespace cloops.microservices.sdk.Tests;

/// <summary>
/// The interceptor from docs/ui-jwt-auth.md. Keep the two the same.
/// </summary>
public sealed class UiReplyInterceptor : INatsConsumerInterceptor
{
    private const string UiPrefix = "orders.ui.";

    public ValueTask<NatsConsumerInterceptorResult> InterceptAsync(
        NatsConsumerInterceptorContext context, CancellationToken ct = default)
    {
        // A JetStream message carries the consumer's ack subject here, not the caller's reply subject.
        return ValueTask.FromResult(context.IsJetStream || IsSafe(context.Subject, context.ReplyTo)
            ? NatsConsumerInterceptorResult.Continue()
            // No reply payload here: it would go to the very subject we do not trust.
            : NatsConsumerInterceptorResult.Reject("Reply subject is not the caller's own inbox"));
    }

    private static bool IsSafe(string subject, string? replyTo)
    {
        if (string.IsNullOrEmpty(replyTo) || !subject.StartsWith(UiPrefix, StringComparison.Ordinal))
        {
            return true;
        }

        var userId = subject.Split('.')[2];
        return replyTo.StartsWith($"_INBOX_{userId}.", StringComparison.Ordinal);
    }
}
