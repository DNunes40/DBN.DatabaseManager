using System.Data.Common;

namespace DBN.DatabaseManager.Abstractions.Helpers
{
    internal static class RowReader
    {
        /// <summary>
        /// Advances to the next row. SQL Server is read synchronously, because its driver processes a large value again
        /// for every network packet when reading asynchronously, so the time grows much faster than the size.
        /// The query itself has already been awaited at this point.
        /// </summary>
        public static ValueTask<bool> NextRowAsync(this DbDataReader reader)
        {
            return reader.GetType().Name == "SqlDataReader" ? new(reader.Read()) : new(reader.ReadAsync());
        }
    }
}
