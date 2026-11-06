using DBN.DatabaseManager.Abstractions.Helpers;

namespace DBN.DatabaseManager.Tests
{
    public class TestNull : IClassFixture<TestFixture>
    {
        private readonly TestFixture _fixture;

        public TestNull(TestFixture fixture)
        {
            _fixture = fixture;
        }

        [Fact]
        public async Task NullTest()
        {
            var provider = FactoryEnumType.Sqlite;

            var sql = @"
                INSERT INTO TestDbExtensions (
                    IntValue,
                    DoubleValue,
                    FloatValue,
                    LongValue,
                    BoolValue,
                    StringValue,
                    SplitValue,
                    JsonValue,
                    DateValue,
                    GuidValue,
                    BlobValue
                )
                VALUES (
                    123,
                    123.45,
                    12.34,
                    123456789,
                    'true',
                    @StringValue,
                    @SplitValue,
                    '{}',
                    '2026-10-10',
                    '00000000-0000-0000-0000-000000000001',
                    X'010203'
                );";

            var _database = _fixture.GetProvider(provider);

            var stringValue = _fixture.GetParameter(provider, "@StringValue", null);
            var splitValue = _fixture.GetParameter(provider, "@SplitValue", DBNull.Value);

            var value = await _database.ExecuteNonQueryAsync(sql, stringValue, splitValue);

            Assert.Null(stringValue.Value);
            Assert.Equal(DBNull.Value, splitValue.Value);

            await _database.DisposeAsync();

            Assert.Equal(1, value);
        }



        //public string GetSqlInsertProvider(FactoryEnumType provider)
        //{
        //    return $"Insert into TestDbExtensions WHERE ID = @id";
        //}

        //[Theory]
        //[MemberData(nameof(ScalarLongValueTestData))]
        //public async Task ScalarLongValue(FactoryEnumType provider, int id, long expected)
        //{
        //    var sql = _fixture.GetSqlProvider(provider, "LongValue");

        //    var _database = _fixture.GetProvider(provider);

        //    var value = await _database.ExecuteScalarAsync<long>(sql,
        //        _fixture.GetParameter(provider, "id", id));

        //    Assert.Equal(expected, value);
        //}

        //[Theory]
        //[MemberData(nameof(ScalarStringValueTestData))]
        //public async Task ScalarStringValue(FactoryEnumType provider, int id, string expected)
        //{
        //    var sql = _fixture.GetSqlProvider(provider, "StringValue");

        //    var _database = _fixture.GetProvider(provider);

        //    var value = await _database.ExecuteScalarAsync<string>(sql,
        //        _fixture.GetParameter(provider, "id", id));

        //    Assert.Equal(expected, value);
        //}

        //public static IEnumerable<object[]> ScalarIntValueTestData
        //{
        //    get
        //    {
        //        var testCases = new[]
        //        {
        //            new { Id = 1, Expected = 42 },
        //            new { Id = 2, Expected = 123 },
        //            new { Id = 4, Expected = -99 }
        //        };

        //        foreach (FactoryEnumType provider in Enum.GetValues<FactoryEnumType>())
        //        {
        //            foreach (var test in testCases)
        //            {
        //                yield return new object[]
        //                {
        //                    provider,
        //                    test.Id,
        //                    test.Expected
        //                };
        //            }
        //        }
        //    }
        //}

        //public static IEnumerable<object[]> ScalarLongValueTestData
        //{
        //    get
        //    {
        //        var testCases = new[]
        //        {
        //            new { Id = 1, Expected = 9999999999L },
        //            new { Id = 2, Expected = 1234567890123L },
        //            new { Id = 4, Expected = -123456789L }
        //        };

        //        foreach (FactoryEnumType provider in Enum.GetValues<FactoryEnumType>())
        //        {
        //            foreach (var test in testCases)
        //            {
        //                yield return new object[]
        //                {
        //                    provider,
        //                    test.Id,
        //                    test.Expected
        //                };
        //            }
        //        }
        //    }
        //}

        //public static IEnumerable<object[]> ScalarStringValueTestData
        //{
        //    get
        //    {
        //        var testCases = new[]
        //        {
        //            new { Id = 1, Expected = "Hello World" },
        //            new { Id = 2, Expected = "Test String" },
        //            new { Id = 4, Expected = "Another Value" }
        //        };

        //        foreach (FactoryEnumType provider in Enum.GetValues<FactoryEnumType>())
        //        {
        //            foreach (var test in testCases)
        //            {
        //                yield return new object[]
        //                {
        //                    provider,
        //                    test.Id,
        //                    test.Expected
        //                };
        //            }
        //        }
        //    }
        //}
    }
}