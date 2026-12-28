using DBN.DatabaseManager.Abstractions;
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
using MySql.Data.MySqlClient;
using Oracle.ManagedDataAccess.Client;
using System.ComponentModel.DataAnnotations.Schema;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;

// usage: Benchmarks <provider> [milliseconds per scenario]
// prints: provider;scenario;median microseconds;bytes allocated per operation
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

var provider = args[0];
var budget = TimeSpan.FromMilliseconds(args.Length > 1 ? int.Parse(args[1]) : 250);

var configuration = new ConfigurationBuilder().AddUserSecrets(Assembly.GetExecutingAssembly(), optional: true).AddEnvironmentVariables().Build();
Environment.SetEnvironmentVariable("TNS_ADMIN", configuration["OracleTnsPath"]);

var connectionString = provider == "SQLITE" ? Path.Combine(AppContext.BaseDirectory, "SQLite.db") : configuration.GetConnectionString(provider)!;

IDbManager Create() => provider switch
{
    "ORACLE" => new OracleDbManager(connectionString),
    "SQLSERVER" => new SqlServerDbManager(connectionString),
    "IRIS" => new IrisDbManager(connectionString),
    "MARIADB" => new MariaDbManager(connectionString),
    "MYSQL" => new MySqlDbManager(connectionString),
    "SQLITE" => new SQLiteDbManager(connectionString),
    _ => throw new ArgumentException($"Unknown provider {provider}")
};

DbParameter Id(object value) => provider switch
{
    "ORACLE" => new OracleParameter("id", value),
    "SQLSERVER" => new SqlParameter("id", value),
    "IRIS" => new IRISParameter("id", value),
    "SQLITE" => new SqliteParameter("id", value),
    _ => new MySqlParameter("id", value)
};

var table = provider == "IRIS" ? "Test.TestDbExtensions" : "TestDbExtensions";
var mark = provider == "ORACLE" ? ":id" : "@id";
var columns = "a.Id, a.IntValue, a.DoubleValue, a.FloatValue, a.LongValue, a.BoolValue, a.StringValue, a.DateValue, a.GuidValue";
var one = $"SELECT {columns} FROM {table} a WHERE a.Id = {mark}";
var rows256 = $"SELECT {columns} FROM {table} a, {table} b, {table} c, {table} d WHERE a.Id < 5 AND b.Id < 5 AND c.Id < 5 AND d.Id < 5";

await using var db = Create();

await Measure("Scalar", () => db.ExecuteScalarAsync<int>($"SELECT IntValue FROM {table} WHERE Id = {mark}", Id(1)));
await Measure("Map 1 row", () => db.MapToAsync<Row>(one, Id(1)));
await Measure("Map 256 rows", () => db.MapToAsync<List<Row>>(rows256));
await Measure("Reader helpers, 256 rows", ReadWithHelpers);
await Measure("DataSet, 256 rows", () => db.ExecuteDataSetAsync(rows256));
await Measure("All columns with LOBs, 16 rows", () => db.ExecuteDataSetAsync($"SELECT a.* FROM {table} a, {table} b WHERE a.Id < 5 AND b.Id < 5"));

var (id, number) = (1, 42);
await Measure("Expression query", provider == "IRIS"
    ? () => db.QuerySingleAsync<IrisRow>(x => x.Id == id && x.IntValue == number)
    : () => db.QuerySingleAsync<Row>(x => x.Id == id && x.IntValue == number));

await Measure("Transaction: insert + rollback", async () =>
{
    await db.BeginTransactionAsync();
    await db.ExecuteNonQueryAsync($"INSERT INTO {table} (Id) VALUES ({mark})", Id(2_000_000_000 + Environment.ProcessId % 1_000_000));
    await db.RollbackTransactionAsync();
});

await Measure("New manager + scalar + dispose", async () =>
{
    await using var fresh = Create();
    await fresh.ExecuteScalarAsync<int>($"SELECT IntValue FROM {table} WHERE Id = {mark}", Id(1));
});

async Task ReadWithHelpers()
{
    await using var reader = await db.ExecuteReaderAsync(rows256);

    while (await reader.ReadAsync())
    {
        reader.GetDBInt("IntValue");
        reader.GetDBDouble("DoubleValue");
        reader.GetDBString("StringValue");
        reader.GetDBDate("DateValue");
        reader.GetDBGuid("GuidValue");
    }
}

async Task Measure(string name, Func<Task> operation)
{
    // Warm up: JIT, statement caches, connection pool
    var clock = Stopwatch.StartNew();
    for (int i = 0; i < 2 || (i < 200 && clock.Elapsed < budget); i++) await operation();

    var times = new List<double>();
    var before = GC.GetTotalAllocatedBytes(precise: true);
    clock.Restart();

    while (times.Count < 3 || clock.Elapsed < budget)
    {
        var start = Stopwatch.GetTimestamp();
        await operation();
        times.Add(Stopwatch.GetElapsedTime(start).TotalMicroseconds);
    }

    var allocated = (GC.GetTotalAllocatedBytes(precise: true) - before) / times.Count;
    times.Sort();
    Console.WriteLine($"{provider};{name};{times[times.Count / 2]:F1};{allocated}");
}

[Table("TestDbExtensions")]
public class Row
{
    public int Id { get; set; }
    public int IntValue { get; set; }
    public double DoubleValue { get; set; }
    public float FloatValue { get; set; }
    public long LongValue { get; set; }
    public bool BoolValue { get; set; }
    public string? StringValue { get; set; }
    public DateTime DateValue { get; set; }
    public Guid GuidValue { get; set; }
}

[Table("Test.TestDbExtensions")]
public class IrisRow : Row { }
