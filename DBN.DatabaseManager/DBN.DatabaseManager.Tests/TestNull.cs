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

            Assert.Equal(1, value);

            await _database.ExecuteNonQueryAsync("DELETE FROM TestDbExtensions WHERE Id = last_insert_rowid()");
        }
    }
}
