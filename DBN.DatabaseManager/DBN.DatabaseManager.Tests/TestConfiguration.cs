using Microsoft.Extensions.Configuration;
using System.Reflection;

namespace DBN.DatabaseManager.Tests
{
    /// <summary>
    /// Loads settings in the same order as an ASP.NET Core application. Later sources win:
    /// appsettings.json, appsettings.{environment}.json, user secrets (Development only), environment variables.
    /// </summary>
    public static class TestConfiguration
    {
        public static string CurrentEnvironment => Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT") ?? "Development";

        public static IConfigurationRoot Load(string basePath, string environment)
        {
            var builder = new ConfigurationBuilder()
                .SetBasePath(basePath)
                .AddJsonFile("appsettings.json", optional: false)
                .AddJsonFile($"appsettings.{environment}.json", optional: true);

            if (environment.Equals("Development", StringComparison.OrdinalIgnoreCase))
            {
                builder.AddUserSecrets(Assembly.GetExecutingAssembly(), optional: true);
            }

            return builder.AddEnvironmentVariables().Build();
        }
    }
}
