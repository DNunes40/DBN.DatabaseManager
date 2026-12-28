# DBN.DatabaseManager

A lightweight, production‑ready, async‑first database management library for .NET — with a unified API across multiple database providers.

✅ Clean & consistent API  
✅ Fully async  
✅ Strongly‑typed mapping  
✅ Expression‑based querying  
✅ Helpers for strings, numbers, dates, booleans, JSON, streams, GUIDs, packages/procedures and functions

✅ Extensive test coverage across all database providers

---

# ✨ Supported Providers

This library ships as separate provider packages, with the shared abstraction layer in a core package.

| Database          | Package Name                          | Interface           |
| ----------------- | ------------------------------------ | ------------------- |
| Oracle            | DBN.DatabaseManager.Oracle            | IOracleDbManager    |
| SQL Server        | DBN.DatabaseManager.SqlServer         | ISqlServerDbManager |
| InterSystems IRIS | DBN.DatabaseManager.InterSystemsIris | IIrisDbManager      |
| SQLite            | DBN.DatabaseManager.SQLite            | ISQLiteDbManager    |
| MySQL             | DBN.DatabaseManager.MySQL              | IMySqlDbManager     |
| MariaDB           | DBN.DatabaseManager.MariaDB           | IMariaDbManager     |
| Shared API        | DBN.DatabaseManager.Abstractions      | IDbManager          |

---

## Created by

Daniel Nunes  
📧 dbnunesg40@hotmail.com

---

# 📦 Installation

The library is packaged as a shared abstraction package plus one provider package per database.

**.NET 10 is the minimum version.** .NET 11 is supported through the same build. Applications on .NET 8 or 9 can stay on version 1.0.2.

Install the base abstraction package and the database provider you need:

```bash
dotnet add package DBN.DatabaseManager.Abstractions
dotnet add package DBN.DatabaseManager.SqlServer
```

Examples for other providers:

```bash
dotnet add package DBN.DatabaseManager.Oracle
dotnet add package DBN.DatabaseManager.SQLite
dotnet add package DBN.DatabaseManager.MySQL
dotnet add package DBN.DatabaseManager.MariaDB
dotnet add package DBN.DatabaseManager.InterSystemsIris
```

> Use only the abstraction package if you are building your own provider implementation. Otherwise, install the matching provider package for your database.

---

# 🚀 Quickstart

### Model

```csharp
using System.ComponentModel.DataAnnotations.Schema;

[Table("TestDbExtensions")]
public class TestDbExtensionsModel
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
```

### Example

```csharp
using DBN.DatabaseManager.Abstractions;
using DBN.DatabaseManager.Oracle;
using Oracle.ManagedDataAccess.Client;

var builder = WebApplication.CreateBuilder(args);

Environment.SetEnvironmentVariable("TNS_ADMIN", @"c:\oraconfig");

builder.Configuration.AddJsonFile("appsettings.json", optional: false, reloadOnChange: true);

var connectionString = builder.Configuration.GetConnectionString("ORACLE") ?? "";

builder.Services.AddScoped<IOracleDbManager>(sp => new OracleDbManager(connectionString));

var app = builder.Build();

app.MapGet("/example1", async (IOracleDbManager dm) =>
{
    var data = await dm.MapToAsync<List<TestDbExtensionsModel>>("SELECT * from TestDbExtensions");
    return Results.Ok(data);
});

app.MapGet("/example2", async (IOracleDbManager dm) =>
{
    var reader = await dm.ExecuteReaderAsync("SELECT * from TestDbExtensions WHERE ID = :id", new OracleParameter("id", 1));

    if (!reader.HasRows)
    {
        return Results.NotFound();
    }

    await reader.ReadAsync();

    var value1 = reader.GetDBInt("IntValue");
    var value2 = reader.GetDBString("StringValue");

    await reader.DisposeAsync();

    return Results.Ok(new { value1, value2 });
});

app.Run();
```

## Multiple connections / named instances

The library supports registering multiple named managers and retrieving them by identifier through the shared service provider.

```csharp
using DBN.DatabaseManager.Abstractions;
using DBN.DatabaseManager.SqlServer;

builder.Services.AddScoped<ISqlServerDbManager>(sp =>
    new SqlServerDbManager(primaryConnectionString, sp, "primary"));

builder.Services.AddScoped<ISqlServerDbManager>(sp =>
    new SqlServerDbManager(secondaryConnectionString, sp, "secondary"));

// Injecting ISqlServerDbManager gives the last one registered. Use it to reach the others by name:
app.MapGet("/example", async (ISqlServerDbManager db) =>
{
    var primary = db.ResolveDbManager<ISqlServerDbManager>("primary");
    return await primary.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM USERS");
});
```

This is useful when you want to hold several database connections simultaneously without sharing state across instances.

---

# 🔐 Connection strings

The library only receives a connection string; where it comes from is up to the application. Keep passwords out of `appsettings.json`:

- **Development:** user secrets. `dotnet user-secrets set "ConnectionStrings:ORACLE" "..."`
- **Production:** environment variables, for example `ConnectionStrings__ORACLE`, or your secret store.

ASP.NET Core loads both without extra code. The tests in this repository work the same way: with `DOTNET_ENVIRONMENT` unset or `Development` they read user secrets, and otherwise `appsettings.{environment}.json` and environment variables. Tests of a provider without a connection string are skipped.

---

# 🗃️ Model Mapping System

## [Table("TABLE_NAME")]

Declares the database table for the model.

Used to:

- identify the table when performing mapped operations
- document the origin of the model

Example:

```csharp
[Table("USERS")]
class UserModel { }
```

## [MapsTo("COLUMN_NAME")]

Binds a property to a database column.

✅Supports:

- different naming conventions
- aliases (`AS`)
- inheritance
- any primitive or convertible type

Example:

```csharp
[MapsTo("FIRST_NAME")]
public string FirstName { get; set; }
```

## [DBFormat("FORMAT")]

Specifies how a DateTime should be parsed when the database returns **string-based date formats**.

Supports:

- custom patterns like `yyyyMMdd`, `yyyyMMddHHmmss`, `dd-MMM-yyyy` and `dd/MM/yyyy`
- nullable and non-nullable DateTime properties

Example:

```csharp
[DBFormat("dd-MMM-yyyy")]
public DateTime BirthDate { get; set; }
```

## [IgnoreMissingColumns]

Used at the **class level**.  
When enabled, missing columns in the database **do not throw exceptions**.

Example:

```csharp
[IgnoreMissingColumns]
class UserModel { ... }
```

✅If a column is not returned → property stays null  
✅No exception thrown  
❌ Without → throws `DatabaseManagerException`

---

## `[IgnoreIfMissing]`

Used at the **property level**.  
Ignores missing columns only for that specific property.

Example:

```csharp
[IgnoreIfMissing]
public string OptionalField { get; set; }
```

---

## Ignored Types (Automatic Rules)

The mapper automatically **ignores** the following properties:

- complex objects
- collections (except `byte[]`, which maps BLOB columns)
- unsupported or complex structures

---

# Key Features

### 🔹 Execute SQL

```csharp
reader = await _databaseManager.ExecuteReaderAsync(sql, params...);
user   = await _databaseManager.QuerySingleAsync<UserModel>(u => u.Id == 20);
users  = await _databaseManager.QueryAsync<UserModel>(u => u.Id == 20);
data   = await _databaseManager.ExecuteDataSetAsync(sql, params...);
rows   = await _databaseManager.ExecuteNonQueryAsync(sql, params...);
value  = await _databaseManager.GetNextSequenceValueAsync("SEQ_NAME");
count  = await _databaseManager.ExecuteScalarAsync<T>(sql, params...);
reader = await _databaseManager.ExecuteStoredProcedureAsync(procedureName, params...);
value  = await _databaseManager.ExecuteFunctionAsync<T>(functionName, params...);
user   = await _databaseManager.MapToAsync<UserModel>(sql, params...)

```

---

# 🔧 Mapping Examples

Single record:

```csharp
var reader = await _databaseManager.ExecuteReaderAsync(sql);
var user   = await reader.MapTo<UserModel>();
```

List mapping:

```csharp
var users = await reader.MapTo<List<UserModel>>();
var names = await reader.MapTo<List<string>>(); // first column only
```

Direct mapping:

```csharp
var model = await _databaseManager.MapToAsync<UserModel>(sql, params...);
```

---

# 📚 Helper Methods

### 🔹 LINQ Expression Queries

Translate a LINQ expression directly into SQL:

```csharp
var user = await _databaseManager.QuerySingleAsync<UserModel>(u => u.Id == "1"); // null when nothing matches

// OR

var users = await _databaseManager.QueryAsync<UserModel>(u => u.Id > "1");
```

Values are always sent as parameters. Supported: comparisons, `&&`, `||`, `!`, `== null`, `HasValue`, and any value that does not depend on the row. Methods on columns, such as `Contains`, are not supported.

## 🔹 Helpers

```csharp
var reader = await _databaseManager.ExecuteReaderAsync(sql, params...);

// OR

var dataSet = await _databaseManager.ExecuteDataSetAsync(sql, params...);
```

## 🔤 String Helpers

```csharp
.GetDBString(string column)
.GetFirstDBString(params string[] columns)
.GetSplitDBStringAt(string column, int index, string separator = ",")

//Examples:

var name = reader.GetDBString("FIRST_NAME");
var val = reader.GetFirstDBString("COL_1", "COL_2"); //"Return the first value that is neither null nor empty.
var lastName = reader.GetSplitDBStringAt("FULL_NAME", 2, ",");
```

## 🔢 Numeric Helpers

```csharp
.GetDBInt(string column)
.GetDBLong(string column)
.GetDBFloat(string column)
.GetDBDouble(string column)

//Examples:

var num1 = reader.GetDBInt("INT_COL");
var num2 = reader.GetDBLong("LONG_COL");
var num3 = reader.GetDBFloat("FLOAT_COL");
var num4 = reader.GetDBDouble("DOUBLE_COL");
```

## 📅 Date/Time Helper

```csharp
.GetDBDate(string column, string format = "")

//Examples:

var date1 = reader.GetDBDate("DOB");
var date2 = reader.GetDBDate("COL_DATE_STRING", "dd/MM/yyyy");
var date3 = reader.GetDBDate("COL_DATE_STRING", "dd/MM/yyyy HH:mm:ss");
```

## 🧬 Guid Helper

```csharp
.GetDBGuid(string column)

//Example:

var guid = reader.GetDBGuid("GUID_COL");
```

## 🟩 Boolean Helper

```csharp
/*
  Supports all variants, case-insensitive:
    - Y / N
    - YES / NO
    - TRUE / FALSE
    - 1 / 0
*/
.GetDBBool(string column)

//Example:

var val = reader.GetDBBool("BOOL_COL");
```

## 🟩 JSON Helper

```csharp
.GetDBParseJson(string column)

//Example:

var obj = reader.GetDBParseJson<ModelClass>("COL_JSON");

if(obj != null){
  Console.WriteLine(obj.Prop1);
}
```

## 🟩 Generic Helper

```csharp
.GetDBValueAs<T>(string column)

//Examples:

int value1 = reader.GetDBValueAs<int>("COL_1");

double value2 = reader.GetDBValueAs<double>("COL_2");

string value3 = reader.GetDBValueAs<string>("COL_3");

DateTime value4 = reader.GetDBValueAs<DateTime>("COL_4");
```

## 🟩 Others

```csharp
.HasColumn(string column)
.GetDBColumns()

//Example:

var isPresent = reader.HasColumn("COL_1");

Console.WriteLine(isPresent);

//

var columns = reader.GetDBColumns();

foreach (var column in columns)
{
    Console.WriteLine(column);
}
```

## 🟩 Exceptions

```csharp
try
{
    var reader = await _database.ExecuteReaderAsync(sql, params..);
    //...
    await reader.DisposeAsync();
}
catch (DatabaseManagerException exc)
{
    var sqlDetail = exc.Sql;
    var parametersDetail = exc.Parameters;
    var message = exc.Message;
    //Log details
}
catch (Exception exc)
{
    var message = exc.Message;
    //Log details
}
```

# 🔁 Transactions

```csharp
await _databaseManager.BeginTransactionAsync();
try {
    await _databaseManager.ExecuteNonQueryAsync(sql);
    await _databaseManager.CommitTransactionAsync();
} catch {
    await _databaseManager.RollbackTransactionAsync();
}
```

- Rollback restores state
- Commit persists
- Fully tested across all providers
- If the connection is lost during a transaction, the next command throws instead of running outside it

---

# 🔢 Sequences

```csharp
var next = await _databaseManager.GetNextSequenceValueAsync("SEQ_NAME");
```

Works with Oracle, SQL Server and MariaDB. SQLite, IRIS and MySQL have no sequences and throw.

---

# 🔁 Package/Procedures

```csharp
var reader = await _databaseManager.ExecuteStoredProcedureAsync("PROC_NAME", params...);
```

This call always returns a data reader as the result. Output parameters are filled in too; SQL Server does so once the reader is closed.

---

# ▶️ Functions

```csharp
var value = await _databaseManager.ExecuteFunctionAsync<T>("FUNC_NAME", params...);
```

This call always returns a value of type T.

---

# 🧪 Test Coverage Summary

Tests included:

- Boolean parsing
- Date parsing (all formats)
- GUID parsing
- Numbers (int, float, long, double, decimal)
- JSON parse + serialize
- Streams (blob)
- Strings + splitting
- Mapping (single & lists)
- Missing column handling
- Expression queries
- Transactions
- Sequences
- DataTables & DataSets
- Packages/Procedures
- Functions
- All providers

---

# 🌟 Example Model

```csharp
[Table("TestDbExtensions")]
public class TestDbExtensionsModel
{
    public int Id { get; set; }
    public int IntValue { get; set; }

    [MapsTo("DoubleValue")]
    public double DoubleValue { get; set; }

    [DBFormat("yyyy-MM-dd")]
    public DateTime DateValue { get; set; }
}
```

---

# 🆕 What changed in 2.0.0

**Requires .NET 10.** Method signatures are the same, but check these when upgrading:

- `QuerySingleAsync` returns `null` when nothing matches. It used to return an empty object.
- `ExecuteScalarAsync` and `ExecuteFunctionAsync` throw when a value cannot be converted. They used to return the default value.
- Using a manager after it is disposed throws. It used to open a connection that was never closed.
- Transaction and mapping errors are now `DatabaseManagerException`, like all others, with the driver's exception as `InnerException`.
- Blank strings read as numbers, dates or booleans become `null` instead of `0`, `0001-01-01` or `false`.
- `[Table(Schema = "...")]` is now used in expression queries.
- Console applications that call `BuildServiceProvider()` need their own reference to `Microsoft.Extensions.DependencyInjection`.

Fixed:

- A connection lost during a transaction no longer lets the remaining commands run outside it.
- Expression queries send values as parameters. This closes an SQL injection hole on MySQL and MariaDB, and fixes `null`, `DateTime`, `Guid` and enum values and non-English cultures.
- SQLite: `DateTime`, `Guid` and `decimal` parameters were stored as empty strings. **Check data written with 1.0.2.**
- Oracle: parameters are matched by name, like the other providers. If the names do not match the SQL, they are matched by position as before.
- Output parameters return their value.
- `DataSet` accepts duplicate column names and loads all result sets.
- Managers can be used in synchronous dependency injection scopes.
- Connection strings no longer appear in error messages.

Performance compared with 1.0.2 (median times, .NET 10; run `DBN.DatabaseManager.Benchmarks/compare.sh` to repeat):

| Mapping 256 rows | 1.0.2    | 2.0.0    | Memory |
| ---------------- | -------- | -------- | ------ |
| Oracle (remote)  | 565 ms   | 124 ms   | -65%   |
| SQLite           | 2.6 ms   | 1.2 ms   | -78%   |
| MySQL            | 6.2 ms   | 4.5 ms   | -26%   |
| MariaDB          | 6.8 ms   | 5.1 ms   | -26%   |
| SQL Server       | 48 ms    | 44 ms    | -84%   |
| IRIS (remote)    | 135 ms   | 133 ms   | -58%   |

---

# 📄 License

MIT
