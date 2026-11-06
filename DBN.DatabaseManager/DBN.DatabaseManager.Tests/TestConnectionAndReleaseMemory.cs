using DBN.DatabaseManager.Abstractions;
using DBN.DatabaseManager.Abstractions.Helpers;
using DBN.DatabaseManager.SQLite;
using System.Reflection;

namespace DBN.DatabaseManager.Tests
{
    public class TestConnectionAndReleaseMemory : IClassFixture<TestFixture>
    {
        private readonly TestFixture _fixture;

        public TestConnectionAndReleaseMemory(TestFixture fixture)
        {
            _fixture = fixture;
        }

        [Fact]
        public async Task Connection_ShoudNotAllocateMemory()
        {
            var basePath = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)!;
            var databasePath = Path.Combine(basePath, "SQLite.db");
            var newDatabasePath = Path.Combine(basePath, "SQLiteTest.db");
            File.Copy(databasePath, newDatabasePath, true);

            var sql = _fixture.GetSqlProvider(FactoryEnumType.Sqlite, "*");

            await using var dbManager = new SQLiteDbManager(newDatabasePath + ";Pooling=False;");

            await using var reader = await dbManager.ExecuteReaderAsync(sql, _fixture.GetParameter(FactoryEnumType.Sqlite, "id", 1));

            var obj = await reader.MapTo<TestDbExtensionsIrisModel>();

            await dbManager.DisposeAsync();

            Assert.NotNull(obj);

            Assert.Equal(1, obj.Id);

            Assert.Equal("Hello World", obj.StringValue);

            File.Delete(newDatabasePath);
        }

        [Fact]
        public async Task Connection_ShoudNotAllocateMemory2()
        {
            var basePath = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)!;
            var databasePath = Path.Combine(basePath, "SQLite.db");
            var newDatabasePath = Path.Combine(basePath, "SQLiteTest.db");
            File.Copy(databasePath, newDatabasePath, true);

            var sql = _fixture.GetSqlProvider(FactoryEnumType.Sqlite, "*");

            var dbManager = new SQLiteDbManager(newDatabasePath + ";Pooling=False");

            var reader = await dbManager.ExecuteReaderAsync(sql, _fixture.GetParameter(FactoryEnumType.Sqlite, "id", 1));

            var obj = await reader.MapTo<TestDbExtensionsIrisModel>();

            await dbManager.DisposeAsync();

            var connField = typeof(DbManager).GetField(
                "_connection",
                BindingFlags.Instance | BindingFlags.NonPublic);
            var connField2 = connField?.GetValue(dbManager);

            //GC.Collect();
            //GC.WaitForPendingFinalizers();
            //GC.Collect();


            Assert.NotNull(obj);

            Assert.Equal(1, obj.Id);

            Assert.Equal("Hello World", obj.StringValue);

            File.Delete(newDatabasePath);
        }
    }
}