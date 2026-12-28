using System.Collections;
using System.Collections.Concurrent;
using System.Data.Common;
using System.Linq.Expressions;
using System.Reflection;

namespace DBN.DatabaseManager.Abstractions.Helpers
{
    /// <summary>
    /// Maps reader rows to objects. Reflection and expression compilation happen once per type;
    /// each query then only has to match its columns to the cached properties.
    /// </summary>
    internal static class FastMapper
    {
        private static readonly ConcurrentDictionary<Type, TypeMap> _typeCache = new();

        public static async Task<object?> MapReaderAsync(DbDataReader reader, Type type)
        {
            if (!TryGetListElement(type, out var elementType))
            {
                return await reader.NextRowAsync().ConfigureAwait(false) ? new RowMapper(reader, type).Map() : null;
            }

            var list = (IList)Activator.CreateInstance(type)!;
            var mapper = new RowMapper(reader, elementType);

            while (await reader.NextRowAsync().ConfigureAwait(false))
            {
                list.Add(mapper.Map());
            }

            return list;
        }

        public static object? MapReader(DbDataReader reader, Type type)
        {
            if (!TryGetListElement(type, out var elementType))
            {
                return reader.Read() ? new RowMapper(reader, type).Map() : null;
            }

            var list = (IList)Activator.CreateInstance(type)!;
            var mapper = new RowMapper(reader, elementType);

            while (reader.Read())
            {
                list.Add(mapper.Map());
            }

            return list;
        }

        private static bool TryGetListElement(Type type, out Type elementType)
        {
            var isList = type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>);
            elementType = isList ? type.GetGenericArguments()[0] : type;
            return isList;
        }

        /// <summary>Maps the rows of one result set.</summary>
        private sealed class RowMapper
        {
            private readonly DbDataReader _reader;
            private readonly Type _type;
            private readonly TypeMap? _map;
            private readonly (int Ordinal, PropertyMap Property)[] _columns = [];

            public RowMapper(DbDataReader reader, Type type)
            {
                _reader = reader;
                _type = type;

                if (!ValueConverter.IsSimpleType(type))
                {
                    _map = _typeCache.GetOrAdd(type, static t => new TypeMap(t));
                    _columns = MatchColumns(reader, _map);
                }
            }

            public object? Map()
            {
                if (_map == null)
                {
                    var value = ValueConverter.ChangeType(_reader.GetValue(0), Nullable.GetUnderlyingType(_type) ?? _type);

                    // A null cannot be stored in a List<int>, so use the type's default there.
                    return value ?? (_type.IsValueType ? Activator.CreateInstance(_type) : null);
                }

                var instance = _map.Create();

                foreach (var (ordinal, property) in _columns)
                {
                    object? value;

                    try
                    {
                        value = ValueConverter.ChangeType(_reader.GetValue(ordinal), property.ValueType, property.Format);
                    }
                    catch (Exception exc) when (exc is InvalidCastException or FormatException)
                    {
                        throw new DatabaseManagerException($"Column '{property.ColumnName}' could not be mapped to '{_type.Name}.{property.Name}': {exc.Message}", exc);
                    }

                    if (value != null)
                    {
                        property.Set(instance, value);
                    }
                }

                return instance;
            }

            private static (int, PropertyMap)[] MatchColumns(DbDataReader reader, TypeMap map)
            {
                var ordinals = new Dictionary<string, int>(reader.FieldCount, StringComparer.OrdinalIgnoreCase);

                for (int i = 0; i < reader.FieldCount; i++)
                {
                    ordinals.TryAdd(reader.GetName(i), i);
                }

                var columns = new List<(int, PropertyMap)>(map.Properties.Length);

                foreach (var property in map.Properties)
                {
                    if (ordinals.TryGetValue(property.ColumnName, out var ordinal))
                    {
                        columns.Add((ordinal, property));
                    }
                    else if (property.IsRequired)
                    {
                        throw new DatabaseManagerException($"Column '{property.ColumnName}' not found for property '{property.Name}' in type '{map.TypeName}'.");
                    }
                }

                return columns.ToArray();
            }
        }

        private sealed class TypeMap
        {
            public string TypeName { get; }
            public Func<object> Create { get; }
            public PropertyMap[] Properties { get; }

            public TypeMap(Type type)
            {
                if (type.IsAbstract || (!type.IsValueType && type.GetConstructor(Type.EmptyTypes) == null))
                {
                    throw new DatabaseManagerException($"Type '{type.Name}' cannot be mapped because it has no public parameterless constructor.");
                }

                TypeName = type.Name;
                Create = Expression.Lambda<Func<object>>(Expression.Convert(Expression.New(type), typeof(object))).Compile();

                bool ignoreMissingColumns = type.GetCustomAttribute<IgnoreMissingColumnsAttribute>() != null;

                Properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                    .Where(p => p.CanWrite && p.GetIndexParameters().Length == 0 && IsMappable(p.PropertyType))
                    .Select(p => new PropertyMap(type, p, ignoreMissingColumns))
                    .ToArray();
            }

            // Collections and nested objects are not columns. Strings and byte arrays are.
            private static bool IsMappable(Type type)
            {
                if (type == typeof(string) || type == typeof(byte[]))
                {
                    return true;
                }

                return !type.IsClass && !typeof(IEnumerable).IsAssignableFrom(type);
            }
        }

        private sealed class PropertyMap
        {
            public string Name { get; }
            public string ColumnName { get; }
            public Type ValueType { get; }
            public string? Format { get; }
            public bool IsRequired { get; }
            public Action<object, object> Set { get; }

            public PropertyMap(Type type, PropertyInfo property, bool ignoreMissingColumns)
            {
                var underlyingType = Nullable.GetUnderlyingType(property.PropertyType);

                Name = property.Name;
                ColumnName = property.GetCustomAttribute<MapsToAttribute>()?.ColumnName ?? property.Name;
                ValueType = underlyingType ?? property.PropertyType;
                Format = property.GetCustomAttribute<DBFormatAttribute>()?.Format;
                IsRequired = !ignoreMissingColumns
                    && property.PropertyType.IsValueType
                    && underlyingType == null
                    && property.GetCustomAttribute<IgnoreIfMissingAttribute>() == null;
                Set = CreateSetter(type, property);
            }

            private static Action<object, object> CreateSetter(Type type, PropertyInfo property)
            {
                var target = Expression.Parameter(typeof(object), "target");
                var value = Expression.Parameter(typeof(object), "value");

                // Structs must be changed inside their box, otherwise only a copy is assigned.
                var instance = type.IsValueType ? Expression.Unbox(target, type) : Expression.Convert(target, type);
                var body = Expression.Assign(Expression.Property(instance, property), Expression.Convert(value, property.PropertyType));

                return Expression.Lambda<Action<object, object>>(body, target, value).Compile();
            }
        }
    }
}
