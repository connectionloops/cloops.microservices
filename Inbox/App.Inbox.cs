using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace CLOOPS.microservices;

public partial class App
{
    private void RegisterInbox()
    {
        if (!appSettings.EnableInbox)
        {
            builder.Services.AddSingleton<IInbox, InboxOff>();
            return;
        }

        if (string.IsNullOrEmpty(appSettings.ConnectionString) || appSettings.InboxRetentionDays < 1)
        {
            throw new InvalidOperationException("ENABLE_INBOX=True needs CNSTR, and INBOX_RETENTION_DAYS of at least 1.");
        }

        builder.Services.AddSingleton<IInbox>(new Inbox(InboxSql.For(DbBackend.For(appSettings.ConnectionString))));
        builder.Services.AddHostedService<InboxCleaner>();
        Log.Information("✅ Registered inbox, remembering messages for {Days} days", appSettings.InboxRetentionDays);
    }
}
