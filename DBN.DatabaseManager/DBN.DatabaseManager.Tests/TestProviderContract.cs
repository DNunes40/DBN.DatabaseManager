using DBN.DatabaseManager.Abstractions;
using DBN.DatabaseManager.Abstractions.Helpers;
using DBN.DatabaseManager.SQLite;
using DBN.DatabaseManager.SqlServer;
using Microsoft.Extensions.DependencyInjection;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Reflection;

namespace DBN.DatabaseManager.Tests
{
    /// <summary>Behaviour that has to be the same for every provider, checked against the real databases.</summary>
    public class TestProviderContract : IClassFixture<TestFixture>
    {
        private readonly TestFixture _fixture;

        public TestProviderContract(TestFixture fixture)
        {
            _fixture = fixture;
        }

        public static TheoryData<FactoryEnumType> Providers => new(Enum.GetValues<FactoryEnumType>());

        private static CancellationToken Token => TestContext.Current.CancellationToken;

        private DbParameter P(FactoryEnumType provider, string name, object? value) => _fixture.GetParameter(provider, name, value);

        private static string Mark(FactoryEnumType provider) => provider == FactoryEnumType.Oracle ? ":" : "@";

        private static DbConnection GetInnerConnection(IDbManager db)
        {
            return (DbConnection)typeof(DbManager).GetField("_connection", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(db)!;
        }

        public enum Number { None = 0, Four = 4 }

        public class NumberModel { public Number Id { get; set; } }

        public class BlobModel { public int Id { get; set; } public byte[]? BlobValue { get; set; } }

        // ---- CRUD and transactions ----

        [Theory]
        [MemberData(nameof(Providers))]
        public async Task Crud_WithParameters(FactoryEnumType provider)
        {
            await using var db = _fixture.CreateManager(provider);

            var (table, m, id) = (TestFixture.GetTable(provider), Mark(provider), Random.Shared.Next(1_000_000, int.MaxValue));
            var date = new DateTime(2025, 2, 3, 4, 5, 6);

            try
            {
                Assert.Equal(1, await db.ExecuteNonQueryAsync(
                    $"INSERT INTO {table} (Id, IntValue, StringValue, DateValue) VALUES ({m}id, {m}num, {m}txt, {m}dat)",
                    P(provider, "id", id), P(provider, "num", 7), P(provider, "txt", "O'Brien \\ é"), P(provider, "dat", date)));

                var select = $"SELECT * FROM {table} WHERE Id = {m}id";
                var row = (await db.ExecuteDataSetAsync(select, P(provider, "id", id))).GetDBRow(0);

                Assert.Equal(7, row.GetDBInt("IntValue"));
                Assert.Equal("O'Brien \\ é", row.GetDBString("StringValue"));
                Assert.Equal(date, row.GetDBDate("DateValue"));

                Assert.Equal(1, await db.ExecuteNonQueryAsync($"UPDATE {table} SET StringValue = {m}txt WHERE Id = {m}id",
                    P(provider, "txt", null), P(provider, "id", id)));
                Assert.Null(await db.ExecuteScalarAsync<string>($"SELECT StringValue FROM {table} WHERE Id = {m}id", P(provider, "id", id)));
            }
            finally
            {
                Assert.Equal(1, await db.ExecuteNonQueryAsync($"DELETE FROM {table} WHERE Id = {m}id", P(provider, "id", id)));
            }

            Assert.Equal(0, await db.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM {table} WHERE Id = {m}id", P(provider, "id", id)));
        }

        [Theory]
        [MemberData(nameof(Providers))]
        public async Task Dispose_RollsBackAnOpenTransaction(FactoryEnumType provider)
        {
            var (table, id) = (TestFixture.GetTable(provider), Random.Shared.Next(1_000_000, int.MaxValue));

            await using (var db = _fixture.CreateManager(provider))
            {
                await db.BeginTransactionAsync();
                await Assert.ThrowsAsync<InvalidOperationException>(db.BeginTransactionAsync);
                Assert.Equal(1, await db.ExecuteNonQueryAsync($"INSERT INTO {table} (Id) VALUES ({id})"));
            }

            await using var check = _fixture.CreateManager(provider);
            Assert.Equal(0, await check.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM {table} WHERE Id = {id}"));
        }

        [Theory]
        [MemberData(nameof(Providers))]
        public async Task ConnectionLostInTransaction_FailsInsteadOfRunningOutsideIt(FactoryEnumType provider)
        {
            await using var db = _fixture.CreateManager(provider);
            var sql = $"SELECT IntValue FROM {TestFixture.GetTable(provider)} WHERE Id = 1";

            await db.BeginTransactionAsync();
            await GetInnerConnection(db).CloseAsync();

            await Assert.ThrowsAsync<DatabaseManagerException>(() => db.ExecuteScalarAsync<int>(sql));

            await db.RollbackTransactionAsync();
            Assert.Equal(42, await db.ExecuteScalarAsync<int>(sql));
        }

        // ---- Connections and disposal ----

        [Theory]
        [MemberData(nameof(Providers))]
        public async Task IdleConnectionLost_Reconnects(FactoryEnumType provider)
        {
            await using var db = _fixture.CreateManager(provider);
            var sql = $"SELECT IntValue FROM {TestFixture.GetTable(provider)} WHERE Id = 1";

            await db.ExecuteScalarAsync<int>(sql);
            await GetInnerConnection(db).CloseAsync();

            Assert.Equal(42, await db.ExecuteScalarAsync<int>(sql));
        }

        [Theory]
        [MemberData(nameof(Providers))]
        public async Task UseAfterDispose_Throws(FactoryEnumType provider)
        {
            var db = _fixture.CreateManager(provider);
            await db.DisposeAsync();
            await db.DisposeAsync();

            var exc = await Assert.ThrowsAsync<DatabaseManagerException>(() => db.ExecuteScalarAsync<int>("SELECT 1"));
            Assert.IsType<ObjectDisposedException>(exc.InnerException);
        }

        [Theory]
        [MemberData(nameof(Providers))]
        public async Task SynchronousScope_DisposesTheConnection(FactoryEnumType provider)
        {
            await using var services = new ServiceCollection().AddScoped(_ => _fixture.CreateManager(provider)).BuildServiceProvider();
            DbConnection connection;

            using (var scope = services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<IDbManager>();
                await db.ExecuteScalarAsync<int>($"SELECT IntValue FROM {TestFixture.GetTable(provider)} WHERE Id = 1");
                connection = GetInnerConnection(db);
            }

            Assert.Equal(ConnectionState.Closed, connection.State);
        }

        [Theory]
        [MemberData(nameof(Providers))]
        public async Task ClosedReaders_AreNotKept(FactoryEnumType provider)
        {
            await using var db = _fixture.CreateManager(provider);

            for (int i = 0; i < 5; i++)
            {
                await using var reader = await db.ExecuteReaderAsync($"SELECT Id FROM {TestFixture.GetTable(provider)} WHERE Id < 5");
            }

            var open = (System.Collections.ICollection)typeof(DbManager).GetField("_openReaders", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(db)!;
            Assert.Single(open);
        }

        [Theory]
        [MemberData(nameof(Providers))]
        public async Task ManagersWorkInParallel(FactoryEnumType provider)
        {
            var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(async _ =>
            {
                await using var db = _fixture.CreateManager(provider);
                return await db.ExecuteScalarAsync<int>($"SELECT IntValue FROM {TestFixture.GetTable(provider)} WHERE Id = 1");
            }));

            Assert.All(results, value => Assert.Equal(42, value));
        }

        [Fact]
        public async Task FailedConnection_DoesNotRevealThePassword()
        {
            await using var db = new SqlServerDbManager("Data Source=localhost,1;User ID=x;Password=S3cretPw;Connect Timeout=1;ConnectRetryCount=0;TrustServerCertificate=True");

            var exc = await Assert.ThrowsAsync<DatabaseManagerException>(() => db.ExecuteScalarAsync<int>("SELECT 1"));
            Assert.DoesNotContain("S3cretPw", exc.ToString());
            await Assert.ThrowsAsync<DatabaseManagerException>(db.BeginTransactionAsync);
        }

        // ---- Parameters ----

        [Theory]
        [MemberData(nameof(Providers))]
        public async Task Parameters_AreMatchedByName(FactoryEnumType provider)
        {
            await using var db = _fixture.CreateManager(provider);
            var (table, m) = (TestFixture.GetTable(provider), Mark(provider));
            var id = P(provider, "id", 1);

            Assert.Equal("Hello World", await db.ExecuteScalarAsync<string>(
                $"SELECT StringValue FROM {table} WHERE Id = {m}id AND IntValue = {m}val", P(provider, "val", 42), id));

            // The same object can be used again, also when the name appears twice
            Assert.Equal("Hello World", await db.ExecuteScalarAsync<string>(
                $"SELECT StringValue FROM {table} WHERE Id = {m}id AND {m}id = 1", id));
        }

        [Fact]
        public async Task Oracle_NamesThatDoNotMatch_AreBoundByPosition()
        {
            var provider = FactoryEnumType.Oracle;
            await using var db = _fixture.CreateManager(provider);

            Assert.Equal("Hello World", await db.ExecuteScalarAsync<string>(
                "SELECT StringValue FROM TestDbExtensions WHERE Id = :first AND IntValue = :second", P(provider, "a", 1), P(provider, "b", 42)));
        }

        [Theory]
        [InlineData(FactoryEnumType.SqlServer, "SET @result = 7")]
        [InlineData(FactoryEnumType.Oracle, "BEGIN :result := 7; END;")]
        public async Task OutputParameter_ReturnsItsValue(FactoryEnumType provider, string sql)
        {
            await using var db = _fixture.CreateManager(provider);
            var result = P(provider, "result", null);
            result.DbType = DbType.Int32;
            result.Direction = ParameterDirection.Output;

            for (int i = 0; i < 2; i++)
            {
                result.Value = null;
                await db.ExecuteNonQueryAsync(sql, result);
                Assert.Equal("7", result.Value?.ToString());
            }
        }

        [Fact]
        public async Task SqlServer_ProcedureReturnsRowsAndOutputParameter()
        {
            var provider = FactoryEnumType.SqlServer;
            await using var db = _fixture.CreateManager(provider);
            await db.ExecuteNonQueryAsync("CREATE PROCEDURE #dbn_test @a INT, @b INT, @total INT OUTPUT AS BEGIN SELECT @a - @b AS Diff; SET @total = @a + @b; END");

            var total = P(provider, "total", null);
            total.DbType = DbType.Int32;
            total.Direction = ParameterDirection.Output;

            await using (var reader = await db.ExecuteStoredProcedureAsync("#dbn_test", P(provider, "a", 5), P(provider, "b", 3), total))
            {
                Assert.True(await reader.ReadAsync(Token));
                Assert.Equal(2, reader.GetDBInt("Diff"));
            }

            Assert.Equal(8, total.Value);
        }

        [Theory]
        [InlineData(FactoryEnumType.MySQL)]
        [InlineData(FactoryEnumType.MariaDb)]
        public async Task MySql_CallPlaceholders_KeepTheirOrder(FactoryEnumType provider)
        {
            await using var db = _fixture.CreateManager(provider);
            Assert.Equal("a-b", await db.ExecuteScalarAsync<string>("SELECT CONCAT(?, '-', ?)", P(provider, "x", "a"), P(provider, "y", "b")));
        }

        // ---- Expression queries ----

        [Theory]
        [MemberData(nameof(Providers))]
        public Task Filters(FactoryEnumType provider)
        {
            return provider == FactoryEnumType.Iris ? CheckFilters<TestDbExtensionsIrisModel>(provider) : CheckFilters<TestDbExtensionsModel>(provider);
        }

        private async Task CheckFilters<T>(FactoryEnumType provider) where T : TestDbExtensionsModel
        {
            await using var db = _fixture.CreateManager(provider);
            var date = new DateTime(2024, 12, 25, 15, 30, 0);
            var guid = Guid.Parse("550e8400-e29b-41d4-a716-446655440000");
            var number = 12.34;
            var text = "Hello World";
            string? nothing = null;
            var injection = "\\') OR 1=1 -- ";
            var culture = CultureInfo.CurrentCulture;

            async Task<string> Ids(System.Linq.Expressions.Expression<Func<T, bool>> filter) => string.Join(",", (await db.QueryAsync(filter)).Select(x => x.Id).Order());

            Assert.Null(await db.QuerySingleAsync<T>(x => x.Id == -5));
            Assert.Equal(1, (await db.QuerySingleAsync<T>(x => x.StringValue == text && x.Id < 5))!.Id);
            Assert.Equal("1", await Ids(x => x.DateValue == date && x.Id < 5));
            Assert.Equal("1", await Ids(x => x.GuidValue == guid && x.Id < 5));
            Assert.Equal("3", await Ids(x => x.StringValue == nothing && x.Id < 5));
            Assert.Equal("1,2,4", await Ids(x => x.StringValue != null && x.Id < 5));
            Assert.Equal("1,2", await Ids(x => !(x.Id > 2) && x.Id > int.Parse("0")));
            Assert.Empty(await Ids(x => x.StringValue == injection && x.Id < 5));

            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("pt-PT");
                Assert.Equal("2", await Ids(x => x.DoubleValue == number && x.Id < 5));
            }
            finally
            {
                CultureInfo.CurrentCulture = culture;
            }

            var exc = await Assert.ThrowsAsync<DatabaseManagerException>(() => db.QueryAsync<T>(x => x.StringValue!.Contains("a")));
            Assert.IsType<NotSupportedException>(exc.InnerException);
        }

        // ---- Results ----

        [Theory]
        [MemberData(nameof(Providers))]
        public async Task Scalars_AreConverted(FactoryEnumType provider)
        {
            await using var db = _fixture.CreateManager(provider);
            var table = TestFixture.GetTable(provider);

            Assert.Equal(Number.Four, await db.ExecuteScalarAsync<Number>($"SELECT Id FROM {table} WHERE Id = 4"));
            Assert.Equal(Guid.Parse("550e8400-e29b-41d4-a716-446655440000"), await db.ExecuteScalarAsync<Guid>($"SELECT GuidValue FROM {table} WHERE Id = 1"));
            Assert.True(await db.ExecuteScalarAsync<bool>($"SELECT BoolValue FROM {table} WHERE Id = 4"));
            Assert.Null(await db.ExecuteScalarAsync<int?>($"SELECT IntValue FROM {table} WHERE Id = 3"));
            Assert.Equal(0, await db.ExecuteScalarAsync<int>($"SELECT IntValue FROM {table} WHERE Id = -1"));
            await Assert.ThrowsAsync<DatabaseManagerException>(() => db.ExecuteScalarAsync<int>($"SELECT StringValue FROM {table} WHERE Id = 1"));
        }

        [Theory]
        [MemberData(nameof(Providers))]
        public async Task Mapping_SimpleTypesEnumsAndBlobs(FactoryEnumType provider)
        {
            await using var db = _fixture.CreateManager(provider);
            var table = TestFixture.GetTable(provider);

            Assert.Equal(["Hello World", "Test String", null], await db.MapToAsync<List<string?>>($"SELECT StringValue FROM {table} WHERE Id < 4 ORDER BY Id"));
            Assert.Equal([42, 123, null], await db.MapToAsync<List<int?>>($"SELECT IntValue FROM {table} WHERE Id < 4 ORDER BY Id"));
            Assert.Equal(Number.Four, (await db.MapToAsync<NumberModel>($"SELECT Id FROM {table} WHERE Id = 4"))!.Id);
            Assert.Equal("HelloBlob"u8.ToArray(), (await db.MapToAsync<BlobModel>($"SELECT Id, BlobValue FROM {table} WHERE Id = 1"))!.BlobValue);

            // Mapping errors carry the SQL, like every other error
            var exc = await Assert.ThrowsAsync<DatabaseManagerException>(() => db.MapToAsync<NumberModel>($"SELECT StringValue AS Id FROM {table} WHERE Id = 1"));
            Assert.Contains("StringValue", exc.Sql);
            Assert.Contains("NumberModel.Id", exc.Message);
        }

        [Theory]
        [MemberData(nameof(Providers))]
        public async Task DataSet_AcceptsDuplicateColumnNames(FactoryEnumType provider)
        {
            await using var db = _fixture.CreateManager(provider);
            var table = TestFixture.GetTable(provider);

            using var dataSet = await db.ExecuteDataSetAsync($"SELECT a.Id, b.Id FROM {table} a INNER JOIN {table} b ON a.Id = b.Id WHERE a.Id < 5");

            Assert.Equal(2, dataSet.GetDBColumns().Distinct().Count());
            Assert.Equal(4, dataSet.GetDBRowsCount());
        }

        [Theory]
        [InlineData(FactoryEnumType.SqlServer)]
        [InlineData(FactoryEnumType.MySQL)]
        [InlineData(FactoryEnumType.MariaDb)]
        [InlineData(FactoryEnumType.Sqlite)]
        public async Task MultipleResultSets(FactoryEnumType provider)
        {
            const string sql = "SELECT 'a' AS x, 'b' AS y; SELECT 'c' AS y, 'd' AS x";
            await using var db = _fixture.CreateManager(provider);

            await using (var reader = await db.ExecuteReaderAsync(sql))
            {
                await reader.ReadAsync(Token);
                Assert.Equal("a", reader.GetDBString("x"));
                await reader.NextResultAsync(Token);
                await reader.ReadAsync(Token);
                Assert.Equal("d", reader.GetDBString("x"));
            }

            using var dataSet = await db.ExecuteDataSetAsync(sql);
            Assert.Equal(2, dataSet.Tables.Count);
        }

        [Fact]
        public async Task SqlServer_LargeValues_AreReadInReasonableTime()
        {
            await using var db = _fixture.CreateManager(FactoryEnumType.SqlServer);
            const string sql = "SELECT REPLICATE(CAST('x' AS NVARCHAR(MAX)), 10000000)";

            // Does not finish in this time when the driver reads it asynchronously
            var timeout = TimeSpan.FromSeconds(30);
            var values = await db.MapToAsync<List<string>>(sql).WaitAsync(timeout, Token);
            using var dataSet = await db.ExecuteDataSetAsync(sql).WaitAsync(timeout, Token);

            Assert.Equal(10_000_000, values![0].Length);
            Assert.Equal(10_000_000, ((string)dataSet.Tables[0].Rows[0][0]).Length);
        }

        [Fact]
        public async Task Dates_CompactFormatsAndBlankStrings()
        {
            await using var db = new SQLiteDbManager(":memory:");
            await using var reader = await db.ExecuteReaderAsync("SELECT '20241225' AS a, '20241225153000' AS b, ' ' AS c");
            await reader.ReadAsync(Token);

            Assert.Equal(new DateTime(2024, 12, 25), reader.GetDBDate("a"));
            Assert.Equal(new DateTime(2024, 12, 25, 15, 30, 0), reader.GetDBDate("b"));
            Assert.Null(reader.GetDBDate("c"));
            Assert.Null(reader.GetDBInt("c"));
        }

        [Theory]
        [InlineData(":memory:")]
        [InlineData("Data Source=:memory:")]
        [InlineData("DataSource=:memory:;Pooling=false")]
        [InlineData("Mode=Memory;Data Source=x")]
        public async Task Sqlite_AcceptsPathsAndConnectionStrings(string connectionString)
        {
            await using var db = new SQLiteDbManager(connectionString);
            Assert.Equal(1, await db.ExecuteScalarAsync<int>("SELECT 1"));
        }
    }
}
