using DBN.DatabaseManager.Abstractions;
using DBN.DatabaseManager.Abstractions.Helpers;
using DBN.DatabaseManager.InterSystemsIris;
using DBN.DatabaseManager.MariaDB;
using DBN.DatabaseManager.MySQL;
using DBN.DatabaseManager.Oracle;
using DBN.DatabaseManager.SQLite;
using DBN.DatabaseManager.SqlServer;
using InterSystems.Data.IRISClient;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MySql.Data.MySqlClient;
using Oracle.ManagedDataAccess.Client;
using System.Data.Common;
using System.Reflection;

namespace DBN.DatabaseManager.Tests
{
    public class TestFixture : IAsyncLifetime
    {
        public ServiceProvider ServiceProvider { get; }

        private readonly IConfigurationRoot _configuration;

        private readonly string _basePath = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)!;

        public TestFixture()
        {
            _configuration = TestConfiguration.Load(_basePath, TestConfiguration.CurrentEnvironment);

            var tnsPath = _configuration["OracleTnsPath"];

            if (!string.IsNullOrWhiteSpace(tnsPath))
            {
                Environment.SetEnvironmentVariable("TNS_ADMIN", tnsPath);
            }

            var services = new ServiceCollection();

            Register<IOracleDbManager>(services, FactoryEnumType.Oracle);
            Register<ISqlServerDbManager>(services, FactoryEnumType.SqlServer);
            Register<IIrisDbManager>(services, FactoryEnumType.Iris);
            Register<ISQLiteDbManager>(services, FactoryEnumType.Sqlite);
            Register<IMariaDbManager>(services, FactoryEnumType.MariaDb);
            Register<IMySqlDbManager>(services, FactoryEnumType.MySQL);

            ServiceProvider = services.BuildServiceProvider();
        }

        // One default manager and two named ones per provider
        private void Register<T>(IServiceCollection services, FactoryEnumType provider) where T : class, IDbManager
        {
            services.AddScoped(_ => (T)CreateManager(provider));
            services.AddScoped(sp => (T)CreateManager(provider, sp, $"{provider}1"));
            services.AddScoped(sp => (T)CreateManager(provider, sp, $"{provider}2"));
        }

        /// <summary>Creates a manager that the caller owns. Skips the test when the provider has no connection string.</summary>
        public IDbManager CreateManager(FactoryEnumType provider, IServiceProvider? services = null, string? identifier = null)
        {
            var cs = GetConnectionString(provider);

            if (services == null || identifier == null)
            {
                return provider switch
                {
                    FactoryEnumType.Oracle => new OracleDbManager(cs),
                    FactoryEnumType.SqlServer => new SqlServerDbManager(cs),
                    FactoryEnumType.Iris => new IrisDbManager(cs),
                    FactoryEnumType.Sqlite => new SQLiteDbManager(cs),
                    FactoryEnumType.MariaDb => new MariaDbManager(cs),
                    FactoryEnumType.MySQL => new MySqlDbManager(cs),
                    _ => throw new ArgumentOutOfRangeException(nameof(provider), provider, null)
                };
            }

            return provider switch
            {
                FactoryEnumType.Oracle => new OracleDbManager(cs, services, identifier),
                FactoryEnumType.SqlServer => new SqlServerDbManager(cs, services, identifier),
                FactoryEnumType.Iris => new IrisDbManager(cs, services, identifier),
                FactoryEnumType.Sqlite => new SQLiteDbManager(cs, services, identifier),
                FactoryEnumType.MariaDb => new MariaDbManager(cs, services, identifier),
                FactoryEnumType.MySQL => new MySqlDbManager(cs, services, identifier),
                _ => throw new ArgumentOutOfRangeException(nameof(provider), provider, null)
            };
        }

        private string GetConnectionString(FactoryEnumType provider)
        {
            if (provider == FactoryEnumType.Sqlite)
            {
                return Path.Combine(_basePath, "SQLite.db;Pooling=false;");
            }

            var connectionString = _configuration.GetConnectionString(provider.ToString().ToUpperInvariant());

            Assert.SkipWhen(string.IsNullOrWhiteSpace(connectionString), $"No connection string is configured for {provider}.");

            return connectionString!;
        }

        public IDbManager GetProvider(FactoryEnumType provider)
        {
            const string identifier = "DEFAULT_CONNECTION";

            return provider switch
            {
                FactoryEnumType.SqlServer => ResolveProvider<ISqlServerDbManager>(identifier),
                FactoryEnumType.Sqlite => ResolveProvider<ISQLiteDbManager>(identifier),
                FactoryEnumType.MySQL => ResolveProvider<IMySqlDbManager>(identifier),
                FactoryEnumType.MariaDb => ResolveProvider<IMariaDbManager>(identifier),
                FactoryEnumType.Oracle => ResolveProvider<IOracleDbManager>(identifier),
                FactoryEnumType.Iris => ResolveProvider<IIrisDbManager>(identifier),
                _ => throw new ArgumentOutOfRangeException(nameof(provider), provider, null)
            };
        }

        public IDbManager ResolveProvider<T>(string identifier) where T : IDbManager
        {
            var managers = ServiceProvider.GetRequiredService<IEnumerable<T>>();

            return managers.First(x => x.Identifier == identifier);
        }

        public static string GetTable(FactoryEnumType provider)
        {
            return provider == FactoryEnumType.Iris ? "Test.TestDbExtensions" : "TestDbExtensions";
        }

        public DbParameter GetParameter(FactoryEnumType provider, string parameterName, object? value)
        {
            return provider switch
            {
                FactoryEnumType.SqlServer => new SqlParameter(parameterName, value),
                FactoryEnumType.Sqlite => new SqliteParameter(parameterName, value),
                FactoryEnumType.MySQL => new MySqlParameter(parameterName, value),
                FactoryEnumType.MariaDb => new MySqlParameter(parameterName, value),
                FactoryEnumType.Oracle => new OracleParameter(parameterName, value),
                FactoryEnumType.Iris => new IRISParameter(parameterName, value),
                _ => throw new ArgumentOutOfRangeException(nameof(provider), provider, null)
            };
        }

        public string GetSqlProvider(FactoryEnumType provider, string column)
        {
            if (provider == FactoryEnumType.Iris)
            {
                return $"SELECT {column} FROM Test.TestDbExtensions WHERE ID = @id";
            }

            if (provider == FactoryEnumType.Oracle)
            {
                return $"SELECT {column} FROM TestDbExtensions WHERE ID = :id";
            }

            return $"SELECT {column} FROM TestDbExtensions WHERE ID = @id";
        }

        public string GetSqlDataProvider(FactoryEnumType provider, string column, object value)
        {
            if (provider == FactoryEnumType.Oracle)
            {
                return $"SELECT '{value}' AS {column} FROM dual";
            }

            return $"SELECT '{value}' AS {column}";
        }

        public string GetSqlAllProvider(FactoryEnumType provider)
        {
            if (provider == FactoryEnumType.Iris)
            {
                return "SELECT * FROM Test.TestDbExtensions WHERE ID < 5 ORDER BY ID ASC";
            }

            return "SELECT * FROM TestDbExtensions WHERE ID < 5 ORDER BY ID ASC";
        }

        public ValueTask InitializeAsync()
        {
            return ValueTask.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            return ServiceProvider.DisposeAsync();
        }
    }
}
