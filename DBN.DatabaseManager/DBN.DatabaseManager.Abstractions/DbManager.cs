using DBN.DatabaseManager.Abstractions.Helpers;
using Microsoft.Extensions.DependencyInjection;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Linq.Expressions;

namespace DBN.DatabaseManager.Abstractions
{
    public abstract class DbManager : IDbManager, IDisposable
    {
        private readonly string _identifier;
        string IDbManager.Identifier { get => _identifier; }

        public readonly IServiceProvider? _serviceProvider;

        private readonly DbProviderFactory _factory;

        private readonly FactoryEnumType? _factoryType;

        private readonly string _connectionString;
        private bool _disposed;

        private DbConnection? _connection;
        private DbTransaction? _transaction;
        private readonly List<(DbCommand Command, DbDataReader Reader)> _openReaders = [];

        public DbManager(string connectionString, DbProviderFactory factory, IServiceProvider? serviceProvider, string? identifier)
        {
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                throw new ArgumentException("Connection string cannot be null or empty.", nameof(connectionString));
            }

            _factory = factory ?? throw new ArgumentNullException(nameof(factory), "DbProviderFactory cannot be null.");

            _serviceProvider = serviceProvider;

            _identifier = identifier ?? "DEFAULT_CONNECTION";

            _factoryType = GetCurrentFactoryType();

            _connectionString = _factoryType == FactoryEnumType.Sqlite ? NormalizeSqliteConnectionString(connectionString) : connectionString;
        }

        public T ResolveDbManager<T>(string identifier) where T : IDbManager
        {
            if (_serviceProvider == null)
            {
                throw new InvalidOperationException(
                    "No IServiceProvider available. Pass an IServiceProvider to the constructor " +
                    "if you want to retrieve a manager by identifier."
                );
            }

            var allManagers = _serviceProvider.GetServices<T>();

            return allManagers.FirstOrDefault(m => m.Identifier == identifier) ?? throw new KeyNotFoundException($"No {typeof(T).Name} registered with identifier '{identifier}'.");
        }

        /// <summary>
        /// Returns the open connection, opening it on first use and reopening it if it was lost while idle.
        /// </summary>
        protected async Task<DbConnection> GetConnection()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(GetType().Name);
            }

            if (_connection != null)
            {
                if (IsOpen(_connection))
                {
                    return _connection;
                }

                if (_transaction != null)
                {
                    // Reconnecting here would run the rest of the caller's work outside the transaction.
                    throw new DatabaseManagerException("The connection was lost while a transaction was active. Roll back the transaction and start again.");
                }

                await _connection.DisposeAsync().ConfigureAwait(false);
                _connection = null;
            }

            // The connection string is left out of the message because it usually contains a password.
            var connection = _factory.CreateConnection() ?? throw new DatabaseManagerException("Failed to create connection.");

            try
            {
                connection.ConnectionString = _connectionString;
                await connection.OpenAsync().ConfigureAwait(false);
            }
            catch
            {
                await connection.DisposeAsync().ConfigureAwait(false);
                throw;
            }

            return _connection = connection;
        }

        private static bool IsOpen(DbConnection connection)
        {
            return (connection.State & ConnectionState.Open) != 0;
        }

        public async Task BeginTransactionAsync()
        {
            if (_transaction != null)
            {
                throw new InvalidOperationException("An async transaction is already active.");
            }

            try
            {
                var connection = await GetConnection().ConfigureAwait(false);
                _transaction = await connection.BeginTransactionAsync().ConfigureAwait(false);
            }
            catch (Exception exc) when (exc is not DatabaseManagerException)
            {
                throw new DatabaseManagerException(exc);
            }
        }

        public Task CommitTransactionAsync()
        {
            return EndTransactionAsync(static transaction => transaction.CommitAsync());
        }

        public Task RollbackTransactionAsync()
        {
            // The server has already rolled back when the connection is gone.
            return EndTransactionAsync(transaction => _connection != null && IsOpen(_connection) ? transaction.RollbackAsync() : Task.CompletedTask);
        }

        private async Task EndTransactionAsync(Func<DbTransaction, Task> end)
        {
            var transaction = _transaction;

            if (transaction == null)
            {
                return;
            }

            try
            {
                await end(transaction).ConfigureAwait(false);
            }
            catch (Exception exc)
            {
                throw new DatabaseManagerException(exc);
            }
            finally
            {
                _transaction = null;
                await transaction.DisposeAsync().ConfigureAwait(false);
            }
        }


        /// <summary>
        /// Lets a provider adjust a command after its text and parameters are set and before it runs.
        /// </summary>
        protected virtual void ConfigureCommand(DbCommand command) { }

        private async Task<DbCommand> CreateCommandAsync(string sql, DbParameter[]? parameters)
        {
            await ReleaseFinishedReadersAsync().ConfigureAwait(false);

            var connection = await GetConnection().ConfigureAwait(false);
            var command = DbCommandHelper.CreateCommand(_factory, connection, sql, _transaction, parameters);

            ConfigureCommand(command);

            return command;
        }

        // A command has to outlive its reader, and the caller owns the reader, so commands are released once their reader is closed.
        private async Task ReleaseFinishedReadersAsync(bool closeAll = false)
        {
            for (int i = _openReaders.Count - 1; i >= 0; i--)
            {
                var (command, reader) = _openReaders[i];

                if (closeAll)
                {
                    try { await reader.DisposeAsync().ConfigureAwait(false); } catch { /* the connection may already be gone */ }
                }

                if (closeAll || reader.IsClosed)
                {
                    _openReaders.RemoveAt(i);
                    DbCommandHelper.Release(command);
                }
            }
        }

        // Keeps the original exception when it already carries the SQL.
        private static bool NeedsSqlDetails(Exception exc)
        {
            return exc is not DatabaseManagerException { Sql.Length: > 0 };
        }

        public async Task<DbDataReader> ExecuteReaderAsync(string sql, params DbParameter[] parameters)
        {
            DbCommand? command = null;

            try
            {
                command = await CreateCommandAsync(sql, parameters).ConfigureAwait(false);
                var reader = await command.ExecuteReaderAsync(CommandBehavior.Default).ConfigureAwait(false);

                _openReaders.Add((command, reader));

                return reader;
            }
            catch (Exception exc)
            {
                var error = new DatabaseManagerException(exc, sql, parameters);

                if (command != null)
                {
                    DbCommandHelper.Release(command);
                }

                throw error;
            }
        }


        /// <summary>
        /// Processes procedure parameters before execution. 
        /// Can be overridden in derived classes to add provider-specific parameters (e.g., Oracle RefCursor).
        /// </summary>
        /// <param name="parameters">The input parameters for the stored procedure.</param>
        /// <returns>The processed array of <see cref="DbParameter"/>.</returns>
        protected virtual DbParameter[] ProcessProcedureParameters(DbParameter[] parameters)
        {
            return parameters;
        }

        public Task<DbDataReader> ExecuteStoredProcedureAsync(string procedureName, params DbParameter[] parameters)
        {
            string sql;

            if (_factoryType == FactoryEnumType.Oracle)
            {
                parameters = ProcessProcedureParameters(parameters);
                sql = $"BEGIN {procedureName}({JoinPlaceholders(parameters)}); END;";
            }
            else if (_factoryType == FactoryEnumType.SqlServer)
            {
                var arguments = parameters.Select(p => Placeholder(p) + (p.Direction is ParameterDirection.Output or ParameterDirection.InputOutput ? " OUTPUT" : ""));
                sql = $"EXEC {procedureName} {string.Join(", ", arguments)};";
            }
            else
            {
                sql = $"CALL {procedureName}({string.Join(", ", parameters.Select(_ => "?"))});";
            }

            return ExecuteReaderAsync(sql, parameters);
        }


        public Task<T?> ExecuteFunctionAsync<T>(string functionName, params DbParameter[] parameters)
        {
            var sql = $"SELECT {functionName}({JoinPlaceholders(parameters)})";

            if (_factoryType == FactoryEnumType.Oracle)
            {
                sql += " FROM DUAL";
            }

            return ExecuteScalarAsync<T>(sql, parameters);
        }

        private string ParameterPrefix => _factoryType == FactoryEnumType.Oracle ? ":" : "@";

        private string Placeholder(DbParameter parameter)
        {
            return parameter.ParameterName.StartsWith(ParameterPrefix) ? parameter.ParameterName : ParameterPrefix + parameter.ParameterName;
        }

        private string JoinPlaceholders(DbParameter[] parameters)
        {
            return string.Join(", ", parameters.Select(Placeholder));
        }


        public Task<T?> QuerySingleAsync<T>(Expression<Func<T, bool>> expr)
        {
            return QueryExpressionAsync<T, T>(expr);
        }

        public async Task<List<T>> QueryAsync<T>(Expression<Func<T, bool>> expr)
        {
            return await QueryExpressionAsync<T, List<T>>(expr).ConfigureAwait(false) ?? [];
        }

        private Task<TResult?> QueryExpressionAsync<T, TResult>(Expression<Func<T, bool>> expr)
        {
            SqlBuilderExpression query;

            try
            {
                query = SqlBuilderExpression.Build(expr, ParameterPrefix, guidsAreText: _factoryType == FactoryEnumType.Sqlite);
            }
            catch (Exception exc)
            {
                return Task.FromException<TResult?>(new DatabaseManagerException(exc));
            }

            using var command = _factory.CreateCommand() ?? throw new DatabaseManagerException("Failed to create command.");

            var parameters = query.Values.Select((value, index) => CreateFilterParameter(command, $"p{index}", value!)).ToArray();

            return MapToAsync<TResult>(query.Sql, parameters);
        }

        /// <summary>Creates a parameter for a filter value, using a type that the provider can bind.</summary>
        private DbParameter CreateFilterParameter(DbCommand command, string name, object value)
        {
            var parameter = command.CreateParameter();
            var hasNativeTypes = _factoryType is FactoryEnumType.SqlServer or FactoryEnumType.Sqlite;

            parameter.ParameterName = name;
            parameter.Value = value switch
            {
                Enum e => Convert.ChangeType(e, Enum.GetUnderlyingType(e.GetType()), CultureInfo.InvariantCulture),
                char c => c.ToString(),
                sbyte n => (short)n,
                ushort n => (int)n,
                uint n => (long)n,
                ulong n => (decimal)n,
                Guid g when !hasNativeTypes => g.ToString(),
                DateOnly d when !hasNativeTypes => d.ToDateTime(TimeOnly.MinValue),
                TimeOnly t when !hasNativeTypes => t.ToTimeSpan(),
                _ => value
            };

            // Without these, the database converts the column instead of the value and cannot use an index on it.
            if (_factoryType == FactoryEnumType.SqlServer && value is string text && text.All(c => c < 128))
            {
                parameter.DbType = DbType.AnsiString;

                if (text.Length <= 4000)
                {
                    parameter.Size = 4000; // one query plan for all lengths
                }
            }
            else if (_factoryType == FactoryEnumType.Oracle && value is DateTime date && date.Ticks % TimeSpan.TicksPerSecond == 0)
            {
                parameter.DbType = DbType.Date; // an Oracle DATE includes the time
            }
            else if (_factoryType == FactoryEnumType.SqlServer && value is DateTime { Year: < 1753 })
            {
                parameter.DbType = DbType.DateTime2;
            }

            return parameter;
        }


        public async Task<DataSet> ExecuteDataSetAsync(string sql, params DbParameter[] parameters)
        {
            try
            {
                await using var reader = await ExecuteReaderAsync(sql, parameters).ConfigureAwait(false);

                var dataSet = new DataSet();

                do
                {
                    // Statements without a result set have no columns. The first table always exists.
                    if (reader.FieldCount > 0 || dataSet.Tables.Count == 0)
                    {
                        dataSet.Tables.Add(await DataTableLoader.LoadAsync(reader).ConfigureAwait(false));
                    }
                }
                while (await reader.NextResultAsync().ConfigureAwait(false));

                return dataSet;
            }
            catch (Exception exc) when (NeedsSqlDetails(exc))
            {
                throw new DatabaseManagerException(exc, sql, parameters);
            }
        }


        public Task<int> ExecuteNonQueryAsync(string sql, params DbParameter[] parameters)
        {
            return ExecuteCommandAsync(sql, parameters, static command => command.ExecuteNonQueryAsync());
        }


        public Task<long> GetNextSequenceValueAsync(string sequenceName)
        {
            var sql = _factoryType == FactoryEnumType.Oracle
                ? $"SELECT {sequenceName}.NEXTVAL FROM DUAL"
                : $"SELECT NEXT VALUE FOR {sequenceName}";

            return ExecuteScalarAsync<long>(sql);
        }


        public Task<T?> ExecuteScalarAsync<T>(string sql, params DbParameter[] parameters)
        {
            return ExecuteCommandAsync(sql, parameters, static async command =>
            {
                var result = await command.ExecuteScalarAsync().ConfigureAwait(false);

                // Strings are returned exactly as stored
                return result is T value ? value : ValueConverter.To<T>(result);
            });
        }

        private async Task<TResult> ExecuteCommandAsync<TResult>(string sql, DbParameter[] parameters, Func<DbCommand, Task<TResult>> execute)
        {
            DbCommand? command = null;

            try
            {
                command = await CreateCommandAsync(sql, parameters).ConfigureAwait(false);
                return await execute(command).ConfigureAwait(false);
            }
            catch (Exception exc)
            {
                throw new DatabaseManagerException(exc, sql, parameters);
            }
            finally
            {
                if (command != null)
                {
                    DbCommandHelper.Release(command);
                }
            }
        }


        public async Task<T?> MapToAsync<T>(string sql, params DbParameter[] parameters)
        {
            try
            {
                await using var reader = await ExecuteReaderAsync(sql, parameters).ConfigureAwait(false);

                return (T?)await FastMapper.MapReaderAsync(reader, typeof(T)).ConfigureAwait(false);
            }
            catch (Exception exc) when (NeedsSqlDetails(exc))
            {
                throw new DatabaseManagerException(exc, sql, parameters);
            }
        }


        /// <summary>
        /// Identifies the SQL dialect. Custom providers return null and use the common syntax: @name parameters and CALL.
        /// </summary>
        private FactoryEnumType? GetCurrentFactoryType()
        {
            return _factory.GetType().Name switch
            {
                "OracleClientFactory" => FactoryEnumType.Oracle,
                "SqlClientFactory" => FactoryEnumType.SqlServer,
                "IRISClientFactory" => FactoryEnumType.Iris,
                "SqliteFactory" => FactoryEnumType.Sqlite,
                "MySqlClientFactory" => FactoryEnumType.MySQL,
                "MariaDbClientFactory" => FactoryEnumType.MariaDb,
                _ => null
            };
        }

        // Accepts a plain file path, optionally followed by options, as well as a complete connection string.
        private static string NormalizeSqliteConnectionString(string connectionString)
        {
            var firstKey = connectionString.Split(';')[0].Split('=');
            var isConnectionString = firstKey.Length > 1 && SqliteKeywords.Contains(firstKey[0].Trim());

            return isConnectionString ? connectionString : $"Data Source={connectionString}";
        }

        private static readonly HashSet<string> SqliteKeywords = new(StringComparer.OrdinalIgnoreCase)
        {
            "Data Source", "DataSource", "Filename", "Mode", "Cache", "Password", "Foreign Keys", "Recursive Triggers",
            "Default Timeout", "Command Timeout", "Pooling", "Vfs"
        };


        public async ValueTask DisposeAsync()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;

            await ReleaseFinishedReadersAsync(closeAll: true).ConfigureAwait(false);

            if (_transaction != null)
            {
                try { await RollbackTransactionAsync().ConfigureAwait(false); } catch { /* closing the connection rolls back as well */ }
            }

            if (_connection != null)
            {
                await _connection.DisposeAsync().ConfigureAwait(false);
                _connection = null;
            }

            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Supports synchronous scopes, such as <c>using var scope = provider.CreateScope()</c>. Prefer <see cref="DisposeAsync"/>.
        /// </summary>
        public void Dispose()
        {
            DisposeAsync().AsTask().GetAwaiter().GetResult();
            GC.SuppressFinalize(this);
        }
    }
}
