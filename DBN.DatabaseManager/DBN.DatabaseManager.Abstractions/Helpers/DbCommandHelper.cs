using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Reflection;

namespace DBN.DatabaseManager.Abstractions.Helpers
{
    internal static class DbCommandHelper
    {
        private static readonly ConcurrentDictionary<Type, PropertyInfo[]> _copyableProperties = new();

        public static DbCommand CreateCommand(DbProviderFactory factory, DbConnection connection, string sql, DbTransaction? transaction, DbParameter[]? parameters)
        {
            var command = factory.CreateCommand() ?? throw new DatabaseManagerException("Failed to create command.");

            try
            {
                command.Connection = connection;
                command.CommandText = sql;

                if (transaction != null)
                {
                    command.Transaction = transaction;
                }

                foreach (var parameter in parameters ?? [])
                {
                    command.Parameters.Add(PrepareParameter(factory, parameter));
                }

                return command;
            }
            catch
            {
                Release(command);
                throw;
            }
        }

        /// <summary>Detaches the parameters, so callers can reuse output parameters, and disposes the command.</summary>
        public static void Release(DbCommand command)
        {
            command.Parameters.Clear();
            command.Dispose();
        }

        /// <summary>
        /// Input parameters are copied, so callers can reuse them across commands and never see them change.
        /// Output parameters are used as they are, because the provider has to write the result back to them.
        /// </summary>
        private static DbParameter PrepareParameter(DbProviderFactory factory, DbParameter source)
        {
            var target = factory.CreateParameter();
            var isSameType = target == null || target.GetType() == source.GetType();

            if (isSameType && source.Direction != ParameterDirection.Input)
            {
                return source;
            }

            if (isSameType && source is ICloneable cloneable)
            {
                target = (DbParameter)cloneable.Clone();

                // Not every provider's Clone() carries these over.
                if (target.Size != source.Size) target.Size = source.Size;
                if (target.Precision != source.Precision) target.Precision = source.Precision;
                if (target.Scale != source.Scale) target.Scale = source.Scale;
            }
            else
            {
                target ??= (DbParameter)Activator.CreateInstance(source.GetType())!;
                CopyProperties(source, target);
            }

            target.Value = source.Value ?? DBNull.Value;
            return target;
        }

        private static void CopyProperties(DbParameter source, DbParameter target)
        {
            var properties = _copyableProperties.GetOrAdd(source.GetType(), static type => type
                .GetProperties(BindingFlags.Instance | BindingFlags.Public)
                .Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0 && p.Name != nameof(DbParameter.Value))
                .ToArray());

            var isSameType = source.GetType() == target.GetType();

            foreach (var property in properties)
            {
                var targetProperty = isSameType ? property : target.GetType().GetProperty(property.Name);

                if (targetProperty == null || !targetProperty.CanWrite)
                {
                    continue;
                }

                try
                {
                    var value = property.GetValue(source);

                    // Size 0 means "not set". Assigning it makes SQLite truncate dates and GUIDs to an empty string.
                    if (value != null && !(property.Name == nameof(DbParameter.Size) && value is 0))
                    {
                        targetProperty.SetValue(target, value);
                    }
                }
                catch (Exception exc) when (exc is TargetInvocationException or ArgumentException)
                {
                    // Some provider-specific properties cannot be assigned in every state or across providers.
                }
            }
        }
    }
}
