using Microsoft.Extensions.Configuration;

namespace DBN.DatabaseManager.Tests
{
    public class TestConfigurationLoading : IDisposable
    {
        private const string Key = "ConnectionStrings:CONFIG_TEST";

        private readonly string _folder = Directory.CreateTempSubdirectory("dbn-config-").FullName;

        public void Dispose() => Directory.Delete(_folder, recursive: true);

        private void Write(string file, string value)
        {
            File.WriteAllText(Path.Combine(_folder, file), $$"""{ "ConnectionStrings": { "CONFIG_TEST": "{{value}}" } }""");
        }

        [Fact]
        public void ShippedAppSettings_IsValidAndHasNoCredentials()
        {
            var configuration = new ConfigurationBuilder().AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json")).Build();

            Assert.All(configuration.GetSection("ConnectionStrings").GetChildren(), c => Assert.Equal("", c.Value));
        }

        [Fact]
        public void Production_UsesTheProductionFileAndIgnoresUserSecrets()
        {
            Write("appsettings.json", "base");
            Write("appsettings.Production.json", "production");

            var configuration = TestConfiguration.Load(_folder, "Production");

            Assert.Equal("production", configuration[Key]);
            Assert.DoesNotContain(configuration.Providers, p => p.ToString()!.Contains("secrets.json"));
        }

        [Fact]
        public void Production_EnvironmentVariablesWin()
        {
            Write("appsettings.json", "base");
            Environment.SetEnvironmentVariable("ConnectionStrings__CONFIG_TEST", "environment");

            try
            {
                Assert.Equal("environment", TestConfiguration.Load(_folder, "Production")[Key]);
            }
            finally
            {
                Environment.SetEnvironmentVariable("ConnectionStrings__CONFIG_TEST", null);
            }
        }

        [Fact]
        public void Development_ReadsUserSecretsAfterTheJsonFiles()
        {
            Write("appsettings.json", "base");

            var providers = TestConfiguration.Load(_folder, "Development").Providers.Select(p => p.ToString()!).ToList();

            Assert.True(providers.FindIndex(p => p.Contains("secrets.json")) > providers.FindIndex(p => p.Contains("appsettings.json")));
        }
    }
}
