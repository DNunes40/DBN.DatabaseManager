using System.Data.Common;
using System.Reflection;

namespace DBN.DatabaseManager.Abstractions.Helpers
{
    internal class DbCommandHelper
    {
        public static DbCommand CreateCommand(DbProviderFactory factory, DbConnection connection, string sql, DbTransaction? transaction, DbParameter[]? parameters = null)
        {
            var command = factory.CreateCommand() ?? throw new DatabaseManagerException("Failed to create command.");

            command.Connection = connection;
            command.CommandText = sql;
            command.CommandType = System.Data.CommandType.Text;

            if (parameters?.Length > 0)
            {
                foreach (var parameter in parameters)
                {
                    command.Parameters.Add(CloneParameter(factory, parameter));
                }
            }

            if (transaction != null)
            {
                command.Transaction = transaction;
            }

            return command;
        }

        private static DbParameter CloneParameter(DbProviderFactory factory, DbParameter source)
        {
            DbParameter copy = factory.CreateParameter() ?? (DbParameter?)Activator.CreateInstance(source.GetType()) ?? throw new DatabaseManagerException("Failed to create command parameter.");

            foreach (var property in source.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public))
            {
                if (!property.CanRead || !property.CanWrite)
                {
                    continue;
                }

                var propertyName = property.Name;
                var targetProperty = copy.GetType().GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public);

                if (targetProperty == null || !targetProperty.CanWrite)
                {
                    continue;
                }

                try
                {
                    if (propertyName == nameof(DbParameter.Value))
                    {
                        targetProperty.SetValue(copy, source.Value ?? DBNull.Value);
                        continue;
                    }

                    var sourceValue = property.GetValue(source);
                    if (sourceValue != null || targetProperty.PropertyType.IsValueType)
                    {
                        targetProperty.SetValue(copy, sourceValue);
                    }
                }
                catch
                {
                    // Some provider-specific parameters expose properties that are not assignable across copies.
                    // Skip the unsupported ones rather than mutating the original parameter object.
                }
            }

            return copy;
        }
    }
}
