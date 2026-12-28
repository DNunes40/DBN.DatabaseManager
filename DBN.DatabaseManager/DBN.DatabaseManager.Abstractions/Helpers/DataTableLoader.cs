using System.Data;
using System.Data.Common;

namespace DBN.DatabaseManager.Abstractions.Helpers
{
    internal static class DataTableLoader
    {
        /// <summary>Loads the current result set. The reader is left open.</summary>
        public static async Task<DataTable> LoadAsync(DbDataReader reader)
        {
            var table = new DataTable();

            for (int i = 0; i < reader.FieldCount; i++)
            {
                table.Columns.Add(GetUniqueName(table, reader.GetName(i)), reader.GetFieldType(i));
            }

            var values = new object[reader.FieldCount];

            table.BeginLoadData();

            while (await reader.NextRowAsync().ConfigureAwait(false))
            {
                for (int i = 0; i < values.Length; i++)
                {
                    values[i] = reader.GetValue(i) ?? DBNull.Value;
                }

                table.Rows.Add(values);
            }

            table.EndLoadData();

            return table;
        }

        // Joins often return the same column name twice, which a DataTable does not allow: Id, Id1, Id2...
        private static string GetUniqueName(DataTable table, string name)
        {
            var unique = name;

            for (int suffix = 1; unique.Length > 0 && table.Columns.Contains(unique); suffix++)
            {
                unique = name + suffix;
            }

            return unique;
        }
    }
}
