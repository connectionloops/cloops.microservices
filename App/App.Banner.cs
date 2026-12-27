using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;

namespace CLOOPS.microservices;

public partial class App
{
    /// <summary>Hides the user, password or token of each server in a comma-separated URL list.</summary>
    internal static string MaskUserInfo(string urls)
    {
        // A password may contain an unescaped comma or @, so only a comma before a scheme separates servers.
        return string.Join(',', Regex.Split(urls, @",(?=\s*\w+://)").Select(Mask));

        static string Mask(string server)
        {
            var host = server.LastIndexOf('@');
            var scheme = server.IndexOf("://", StringComparison.Ordinal);
            return host < 0 ? server : $"{(scheme < 0 || scheme > host ? "" : server[..(scheme + 3)])}***{server[host..]}";
        }
    }

    private void PrintBanner(Func<BaseAppSettings, WebApplicationBuilder, string>? introMessageProvider)
    {
        string introMessage = introMessageProvider != null
            ? introMessageProvider(appSettings, builder)
            : $@"
             _____                            _   _               _                           
            / ____|                          | | (_)             | |                          
            | |     ___  _ __  _ __   ___  ___| |_ _  ___  _ __   | |     ___   ___  _ __  ___ 
            | |    / _ \| '_ \| '_ \ / _ \/ __| __| |/ _ \| '_ \  | |    / _ \ / _ \| '_ \/ __|
            | |___| (_) | | | | | | |  __/ (__| |_| | (_) | | | | | |___| (_) | (_) | |_) \__ \
            \_____\___/|_| |_|_| |_|\___|\___|\__|_|\___/|_| |_| |______\___/ \___/| .__/|___/
                                                                                    | |        
                                                                                    |_|        
            ╔╦╗┬┌─┐┬─┐┌─┐┌─┐┌─┐┬─┐┬  ┬┬┌─┐┌─┐┌─┐
            ║║║││  ├┬┘│ │└─┐├┤ ├┬┘└┐┌┘││  ├┤ └─┐
            ╩ ╩┴└─┘┴└─└─┘└─┘└─┘┴└─ └┘ ┴└─┘└─┘└─┘

            App:                     {appSettings.AssemblyName}
            Env:                     {builder.Environment.EnvironmentName}
            NATS URL:                {MaskUserInfo(appSettings.NatsURL)}
            TB Addresses:            {appSettings.TigerBeetleAddresses}
            TB Cluster ID:           {appSettings.TigerBeetleClusterId}
            OTEL Endpoint:           {appSettings.OtelEndpoint}
            Cluster:                 {appSettings.Cluster}
            Enable NATS Consumers:   {appSettings.EnableNatsConsumers}
            Snowflake ID:            {(appSettings.EnableSnowflakeId ? $"enabled (generator-id {appSettings.SnowflakeGeneratorId})" : "disabled")}
        ";
        Console.WriteLine(introMessage);
        Console.WriteLine("Boostrapping app...");
    }
}
