using DBN.DatabaseManager.Abstractions;
using Oracle.ManagedDataAccess.Client;
using System.Data;
using System.Data.Common;

namespace DBN.DatabaseManager.Oracle
{
    public class OracleDbManager : DbManager, IOracleDbManager
    {
        private const long DriverFetchSize = 256 * 1024;
        private const long LargerFetchSize = 1024 * 1024;
        private const int InlineLobSize = 4000;

        public OracleDbManager(string connectionString) : base(connectionString, OracleClientFactory.Instance, null, null) { }

        public OracleDbManager(string connectionString, IServiceProvider serviceProvider, string identifier) : base(connectionString, OracleClientFactory.Instance, serviceProvider, identifier) { }

        /// <summary>
        /// Adds the output cursor that returns the procedure's rows, unless the caller already passed one.
        /// </summary>
        protected override DbParameter[] ProcessProcedureParameters(DbParameter[] parameters)
        {
            if (parameters.Any(p => p is OracleParameter { OracleDbType: OracleDbType.RefCursor }))
            {
                return parameters;
            }

            var cursor = new OracleParameter
            {
                ParameterName = "rc",
                OracleDbType = OracleDbType.RefCursor,
                Direction = ParameterDirection.Output
            };

            return [.. parameters, cursor];
        }

        protected override void ConfigureCommand(DbCommand command)
        {
            if (command is not OracleCommand oracleCommand)
            {
                return;
            }

            // Oracle binds by position unless told otherwise, while every other provider binds by name.
            // Bind by name whenever the names match the SQL, and keep binding by position when they do not.
            oracleCommand.BindByName = oracleCommand.Parameters.Count > 0 && AllNamesAreInSql(oracleCommand);

            // The driver's defaults need many round trips: few rows at a time, and one more for every LOB.
            // Values set through OracleConfiguration are left alone.
            if (oracleCommand.FetchSize == DriverFetchSize)
            {
                oracleCommand.FetchSize = LargerFetchSize;
            }

            // Only small LOBs travel with the row, so that rows with large ones do not fill the memory.
            if (oracleCommand.InitialLOBFetchSize == 0)
            {
                oracleCommand.InitialLOBFetchSize = InlineLobSize;
            }
        }

        private static bool AllNamesAreInSql(OracleCommand command)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (OracleParameter parameter in command.Parameters)
            {
                var name = parameter.ParameterName?.TrimStart(':') ?? "";

                if (name.Length == 0 || !names.Add(name) || !ContainsPlaceholder(command.CommandText, ":" + name))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool ContainsPlaceholder(string sql, string placeholder)
        {
            for (int start = 0; (start = sql.IndexOf(placeholder, start, StringComparison.OrdinalIgnoreCase)) >= 0; start++)
            {
                int end = start + placeholder.Length;

                // ":id" must not match ":id2"
                if (end == sql.Length || !(char.IsLetterOrDigit(sql[end]) || sql[end] is '_' or '$' or '#'))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
