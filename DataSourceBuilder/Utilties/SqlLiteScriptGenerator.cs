using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Data.Common;
using System.Reflection;
using System.Text;
using Gears.Data.Conversion.Extensions;

namespace Gears.Data.SqlLite.DataSourceBuilder;

/// <summary>
/// Generates CREATE/ALTER TABLE and index scripts from a record's Db* attributes, the same
/// way <c>MsSqlScriptGenerator</c> does for SQL Server, adapted for what SQLite actually
/// supports: no schemas (<see cref="DbTableAttribute.Schema"/> is ignored, matching
/// <c>SqlLiteDataSourceBuilder.CreateSchema</c>/<c>DeleteSchema</c> which both throw), no
/// clustered/filtered-with-options indexes (there is no SQLite equivalent of
/// <c>MsSqlIndexAttribute</c>, so only the base <see cref="DbIndexAttribute"/> members apply),
/// and no <c>ALTER COLUMN</c> - a type or nullability change is emitted as a full table
/// rebuild (SQLite's standard "copy, drop, rename" pattern), while adding/dropping columns and
/// indexes uses SQLite's own direct <c>ALTER TABLE</c> support.
/// </summary>
public class SqlLiteScriptGenerator
{
    /// <summary>
    /// The table and index script generators.
    /// </summary>
    public static class SqlTableGenerator
    {
        /// <summary>
        /// Generates a comprehensive CREATE TABLE script with indexes, driven entirely by
        /// this record type's Db* attributes.
        /// </summary>
        public static string GenerateCompleteScript<T>(SqlGenerationOptions? options = null)
            where T : class, IRecord
        {
            options ??= new SqlGenerationOptions();

            var sql = new StringBuilder();
            sql.AppendLine(GenerateCreateTableScript<T>(options));

            if (options.GenerateIndexes)
            {
                foreach (var indexScript in GenerateIndexScripts<T>(options))
                {
                    sql.AppendLine();
                    sql.AppendLine(indexScript);
                }
            }

            return sql.ToString();
        }

        /// <summary>
        /// Inspects the live database via <paramref name="connection"/> and generates either a
        /// CREATE TABLE script (table does not exist yet) or an ALTER TABLE script (table
        /// exists and needs to catch up to the current record definition).
        /// </summary>
        public static string GenerateCreateOrAlterScript<T>(DbConnection connection, SqlGenerationOptions? options = null)
            where T : class, IRecord
        {
            options ??= new SqlGenerationOptions();
            var tableName = ResolveTableName(typeof(T), options);

            return TableExists(connection, tableName)
                ? GenerateAlterTableScript<T>(connection, options)
                : GenerateCompleteScript<T>(options);
        }

        /// <summary>
        /// Generates CREATE TABLE script from the record's Db* attributes.
        /// </summary>
        public static string GenerateCreateTableScript<T>(SqlGenerationOptions? options = null)
            where T : class, IRecord
        {
            var entityType = typeof(T);
            options ??= new SqlGenerationOptions();
            var tableName = ResolveTableName(entityType, options);
            var properties = GetMappedProperties(entityType);
            return BuildCreateTableSql(entityType, tableName, properties, options);
        }

        private static string BuildCreateTableSql(Type entityType, string tableName, PropertyInfo[] properties, SqlGenerationOptions options)
        {
            var sql = new StringBuilder();

            if (options.IncludeComments)
            {
                sql.AppendLine($"-- Table: \"{tableName}\"");
                sql.AppendLine($"-- Generated from: {entityType.FullName}");
                sql.AppendLine($"-- Generated on: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
                sql.AppendLine();
            }

            if (options.DropIfExists)
            {
                sql.AppendLine($"DROP TABLE IF EXISTS \"{tableName}\";");
                sql.AppendLine();
            }

            sql.AppendLine($"CREATE TABLE \"{tableName}\" (");

            var columnDefinitions = properties.Select(p => GenerateColumnDefinition(p, options)).ToList();
            sql.AppendLine(string.Join(",\n", columnDefinitions.Select(c => $"    {c}")));
            sql.AppendLine($",\n    PRIMARY KEY (\"{GetColumnName(properties.First(IsPrimaryKeyProperty))}\")");

            sql.AppendLine(");");

            return sql.ToString();
        }

        /// <summary>
        /// Generates ALTER TABLE/INDEX statements to bring an existing table in line with the
        /// record's current Db* attributes. Added/removed columns use SQLite's own
        /// <c>ALTER TABLE ... ADD/DROP COLUMN</c> directly. SQLite has no <c>ALTER COLUMN</c>,
        /// so a column whose type or nullability changed triggers a full table rebuild instead
        /// (create the new shape under a temp name, copy the surviving columns across, drop
        /// the old table, rename the new one into place) - gated the same as every other
        /// destructive change behind <see cref="SqlGenerationOptions.AllowDestructiveChanges"/>,
        /// which defaults to true since this generator targets early development rather than
        /// production migrations. Every index is dropped and recreated so the end state always
        /// matches the model.
        /// </summary>
        public static string GenerateAlterTableScript<T>(DbConnection connection, SqlGenerationOptions? options = null)
            where T : class, IRecord
        {
            var entityType = typeof(T);
            options ??= new SqlGenerationOptions();
            var tableName = ResolveTableName(entityType, options);

            var snapshot = GetTableSnapshot(connection, tableName)
                ?? throw new InvalidOperationException(
                    $"Table \"{tableName}\" does not exist; use GenerateCreateTableScript instead.");

            var properties = GetMappedProperties(entityType);
            var targetColumns = properties.ToDictionary(GetColumnName, p => p, StringComparer.OrdinalIgnoreCase);

            var columnsToAdd = targetColumns
                .Where(kv => !snapshot.Columns.Any(c => string.Equals(c.Name, kv.Key, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            var columnsChanged = options.AllowDestructiveChanges && targetColumns.Any(kv =>
            {
                var existing = snapshot.Columns.FirstOrDefault(c => string.Equals(c.Name, kv.Key, StringComparison.OrdinalIgnoreCase));
                return existing != null
                    && (!string.Equals(existing.SqlType, GetSqlType(kv.Value), StringComparison.OrdinalIgnoreCase)
                        || existing.IsNullable != IsNullableColumn(kv.Value));
            });

            var sql = new StringBuilder();
            if (options.IncludeComments)
            {
                sql.AppendLine($"-- Altering table \"{tableName}\"");
                sql.AppendLine();
            }

            if (columnsChanged)
            {
                sql.AppendLine(GenerateTableRebuildScript(entityType, tableName, properties, snapshot, options));
            }
            else
            {
                foreach (var (_, property) in columnsToAdd)
                    sql.AppendLine($"ALTER TABLE \"{tableName}\" ADD COLUMN {GenerateColumnDefinition(property, options, forAlterAdd: true)};");

                if (options.AllowDestructiveChanges)
                {
                    foreach (var existingColumn in snapshot.Columns)
                    {
                        if (!targetColumns.ContainsKey(existingColumn.Name))
                            sql.AppendLine($"ALTER TABLE \"{tableName}\" DROP COLUMN \"{existingColumn.Name}\";");
                    }
                }
            }

            if (options.GenerateIndexes)
            {
                if (options.AllowDestructiveChanges)
                {
                    foreach (var existingIndexName in snapshot.IndexNames)
                        sql.AppendLine($"DROP INDEX IF EXISTS \"{existingIndexName}\";");
                }

                foreach (var index in GetIndexDefinitions(entityType, tableName))
                    sql.AppendLine(GenerateIndexScript(index, tableName));
            }

            return sql.ToString();
        }

        private static string GenerateTableRebuildScript(Type entityType, string tableName, PropertyInfo[] properties, TableSnapshot snapshot, SqlGenerationOptions options)
        {
            var tempTableName = $"{tableName}_new";
            var sharedColumns = properties.Select(GetColumnName)
                .Where(name => snapshot.Columns.Any(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            var columnList = string.Join(", ", sharedColumns.Select(c => $"\"{c}\""));

            var sql = new StringBuilder();
            if (options.IncludeComments)
                sql.AppendLine("-- Column type/nullability changed; SQLite has no ALTER COLUMN, so the table is rebuilt.");
            sql.AppendLine("PRAGMA foreign_keys = OFF;");
            sql.AppendLine("BEGIN TRANSACTION;");
            sql.AppendLine(BuildCreateTableSql(entityType, tempTableName, properties, options with { IncludeComments = false, DropIfExists = false }));
            sql.AppendLine($"INSERT INTO \"{tempTableName}\" ({columnList}) SELECT {columnList} FROM \"{tableName}\";");
            sql.AppendLine($"DROP TABLE \"{tableName}\";");
            sql.AppendLine($"ALTER TABLE \"{tempTableName}\" RENAME TO \"{tableName}\";");
            sql.AppendLine("COMMIT;");
            sql.AppendLine("PRAGMA foreign_keys = ON;");
            return sql.ToString();
        }

        /// <summary>
        /// The <c>Id</c> property is always the primary key (BLOB, NOT NULL) - it is generated
        /// application-side via <c>KeyValueGenerator</c>, not by the database, mirroring the
        /// convention <c>EFCoreDataSource.ConfigureKey</c> hard-codes for every
        /// provider (SQLite's own <c>ConfigureKey</c> override additionally applies a byte
        /// converter, which only matters to EF - the raw column is still a 12-byte blob).
        /// </summary>
        private static string GenerateColumnDefinition(PropertyInfo property, SqlGenerationOptions options, bool forAlterAdd = false)
        {
            var isPrimaryKey = IsPrimaryKeyProperty(property);
            var columnName = GetColumnName(property);
            var sqlType = GetSqlType(property);
            var isNullable = !isPrimaryKey && IsNullableColumn(property);

            var parts = new List<string> { $"\"{columnName}\"", sqlType, isNullable ? "NULL" : "NOT NULL" };

            // SQLite refuses ALTER TABLE ... ADD COLUMN with NOT NULL unless a default is
            // supplied (existing rows need a value); a brand-new CREATE TABLE has no rows yet,
            // so this is only needed in the ALTER path.
            if (forAlterAdd && !isNullable)
                parts.Add($"DEFAULT {GetDefaultLiteralForAdd(sqlType)}");

            if (options.IncludeComments)
            {
                var summary = GetPropertySummary(property);
                if (!string.IsNullOrEmpty(summary))
                    return $"{string.Join(" ", parts)} -- {summary}";
            }

            return string.Join(" ", parts);
        }

        private static string GetDefaultLiteralForAdd(string sqlType) => sqlType switch
        {
            "INTEGER" or "REAL" => "0",
            "BLOB" => "x''",
            _ => "''"
        };

        /// <summary>
        /// Generates CREATE INDEX statements from <see cref="DbIndexAttribute"/>, grouped by
        /// <c>GroupId</c> the same way <c>SqlLiteDataSource.BuildIndexes</c> groups them for
        /// the EF model. There is no SQLite-specific index attribute (no clustering/compression
        /// concept to express), so unlike MsSql's generator only the base attribute's members
        /// (Unique, IsDecendng, Name, GroupId, FilterSql) are read.
        /// </summary>
        private static List<string> GenerateIndexScripts<T>(SqlGenerationOptions options)
        {
            var entityType = typeof(T);
            var tableName = ResolveTableName(entityType, options);
            return GetIndexDefinitions(entityType, tableName)
                .Select(idx => GenerateIndexScript(idx, tableName))
                .ToList();
        }

        private static List<IndexDefinition> GetIndexDefinitions(Type entityType, string tableName)
        {
            var indexedProperties = GetMappedProperties(entityType)
                .Where(p => p.GetCustomAttribute<DbIndexAttribute>() != null)
                .ToList();

            var definitions = new List<IndexDefinition>();

            var individual = indexedProperties.Where(p => p.GetCustomAttribute<DbIndexAttribute>()!.GroupId < 0);
            foreach (var property in individual)
                definitions.Add(BuildIndexDefinition(new[] { property }, tableName));

            var groups = indexedProperties.Where(p => p.GetCustomAttribute<DbIndexAttribute>()!.GroupId >= 0)
                .GroupBy(p => p.GetCustomAttribute<DbIndexAttribute>()!.GroupId);
            foreach (var group in groups)
                definitions.Add(BuildIndexDefinition(group, tableName));

            return definitions;
        }

        private static IndexDefinition BuildIndexDefinition(IEnumerable<PropertyInfo> group, string tableName)
        {
            var properties = group.ToList();
            var columns = properties.Select(GetColumnName).ToArray();
            var indexAttributes = properties.Select(p => p.GetCustomAttribute<DbIndexAttribute>()!).ToList();

            var name = indexAttributes.FirstOrDefault(a => !string.IsNullOrEmpty(a.Name))?.Name;
            var filterSql = indexAttributes.FirstOrDefault(a => a.IsFiltered)?.FilterSql;

            return new IndexDefinition(
                Name: !string.IsNullOrEmpty(name) ? name : $"IX_{tableName}_{string.Join('_', columns)}",
                Columns: columns,
                Unique: indexAttributes.Any(a => a.Unique),
                Descending: indexAttributes.Any(a => a.IsDecendng),
                FilterSql: filterSql);
        }

        private static string GenerateIndexScript(IndexDefinition index, string tableName)
        {
            var sql = new StringBuilder("CREATE ");
            if (index.Unique)
                sql.Append("UNIQUE ");
            sql.Append($"INDEX \"{index.Name}\" ON \"{tableName}\" (");
            sql.Append(string.Join(", ", index.Columns.Select(c => index.Descending ? $"\"{c}\" DESC" : $"\"{c}\"")));
            sql.Append(')');

            if (!string.IsNullOrEmpty(index.FilterSql))
                sql.Append($" WHERE {index.FilterSql}");

            sql.Append(';');
            return sql.ToString();
        }

        /// <summary>
        /// Extracts property summary from XML documentation comments
        /// </summary>
        private static string? GetPropertySummary(PropertyInfo property)
        {
            // This is a simplified version - you could use reflection to read XML docs
            // or implement a more sophisticated documentation reader
            return null;
        }

        /// <summary>
        /// Gets all properties that should be mapped to database columns: not ignored
        /// (<see cref="DbIgnoreAttribute"/>), not a navigation handled by
        /// <see cref="DbHasOneAttribute"/>/<see cref="DbHasManyAttribute"/>/
        /// <see cref="DbOwnsOneAttribute"/>/<see cref="DbOwnsManyAttribute"/> - this generator
        /// does not yet emit foreign keys or owned-type table splitting for those, same
        /// limitation as the MsSql generator.
        /// </summary>
        private static PropertyInfo[] GetMappedProperties(Type entityType)
        {
            return entityType.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.CanRead && p.CanWrite)
                .Where(p => !p.Ignore())
                .Where(p => !HasRelationshipAttribute(p))
                .Where(IsScalarColumnType)
                .OrderBy(p => IsPrimaryKeyProperty(p) ? 0 : 1)
                .ThenBy(p =>
                {
                    var order = p.GetCustomAttribute<DbColumnAttribute>()?.Order ?? -1;
                    return order < 0 ? int.MaxValue : order;
                })
                .ToArray();
        }

        private static bool HasRelationshipAttribute(PropertyInfo property)
            => property.GetCustomAttribute<DbHasOneAttribute>() != null
            || property.GetCustomAttribute<DbHasManyAttribute>() != null
            || property.GetCustomAttribute<DbOwnsOneAttribute>() != null
            || property.GetCustomAttribute<DbOwnsManyAttribute>() != null;

        private static bool IsScalarColumnType(PropertyInfo property)
        {
            var underlyingType = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            if (underlyingType.IsEnum || underlyingType.IsPrimitive)
                return true;
            if (property.GetCustomAttribute<DbHasConversionAttribute>() != null)
                return true;
            return underlyingType == typeof(string)
                || underlyingType == typeof(byte[])
                || underlyingType == typeof(Key)
                || underlyingType == typeof(Guid)
                || underlyingType == typeof(decimal)
                || underlyingType == typeof(DateTime)
                || underlyingType == typeof(DateOnly)
                || underlyingType == typeof(TimeOnly)
                || underlyingType == typeof(TimeSpan);
        }

        private static bool IsPrimaryKeyProperty(PropertyInfo property)
            => property.Name == nameof(IRecord.Id) && property.PropertyType == typeof(Key);

        private static string GetColumnName(PropertyInfo property)
            => property.GetCustomAttribute<DbColumnAttribute>()?.Name?.ToSnakeCase() ?? property.Name;

        private static bool IsNullableColumn(PropertyInfo property)
        {
            if (IsPrimaryKeyProperty(property))
                return false;
            if (property.GetCustomAttribute<RequiredAttribute>() != null)
                return false;
            return IsNullableType(property.PropertyType);
        }

        /// <summary>
        /// SQLite has no concept of schemas (<c>SqlLiteDataSourceBuilder.CreateSchema</c>/
        /// <c>DeleteSchema</c> both throw), so <see cref="DbTableAttribute.Schema"/> is never
        /// consulted here, unlike the MsSql generator.
        /// </summary>
        private static string ResolveTableName(Type entityType, SqlGenerationOptions options)
        {
            var tableAttribute = entityType.GetCustomAttribute<DbTableAttribute>();
            return options.TableName ?? tableAttribute?.Name ?? entityType.Name;
        }

        /// <summary>
        /// Maps to SQLite's storage classes/type affinities rather than SQL Server types.
        /// Honors an explicit <see cref="DbColumnAttribute.TypeName"/> first, then
        /// <see cref="DbHasConversionAttribute.ConvertToType"/> when the property has a value
        /// conversion, falling back to the property's own type. Lengths (<c>MaxLength</c>,
        /// etc.) are deliberately not applied - SQLite accepts but never enforces a declared
        /// length, so adding one would be misleading rather than useful.
        /// </summary>
        private static string GetSqlType(PropertyInfo property)
        {
            var columnAttribute = property.GetCustomAttribute<DbColumnAttribute>();
            if (!string.IsNullOrEmpty(columnAttribute?.TypeName))
                return columnAttribute.TypeName;

            if (IsPrimaryKeyProperty(property))
                return "BLOB";

            var conversion = property.GetCustomAttribute<DbHasConversionAttribute>();
            var propertyType = conversion?.ConvertToType ?? property.PropertyType;
            var underlyingType = Nullable.GetUnderlyingType(propertyType) ?? propertyType;

            if (underlyingType == typeof(Key))
                return "BLOB";
            if (underlyingType.IsEnum)
                return "INTEGER";

            switch (Type.GetTypeCode(underlyingType))
            {
                case TypeCode.Boolean:
                case TypeCode.Byte:
                case TypeCode.SByte:
                case TypeCode.Int16:
                case TypeCode.UInt16:
                case TypeCode.Int32:
                case TypeCode.UInt32:
                case TypeCode.Int64:
                case TypeCode.UInt64:
                    return "INTEGER";
                case TypeCode.Single:
                case TypeCode.Double:
                    return "REAL";
                case TypeCode.Decimal:
                    // Stored as TEXT, not REAL, to avoid floating-point precision loss - matches
                    // the modern Microsoft.EntityFrameworkCore.Sqlite default conversion for decimal.
                    return "TEXT";
                case TypeCode.DateTime:
                    return "TEXT";
                case TypeCode.String:
                    return "TEXT";
                default:
                    break;
            }

            if (underlyingType == typeof(Guid))
                return "TEXT";
            if (underlyingType == typeof(byte[]))
                return "BLOB";
            if (underlyingType == typeof(DateOnly) || underlyingType == typeof(TimeOnly) || underlyingType == typeof(TimeSpan))
                return "TEXT";

            return "TEXT";
        }

        /// <summary>
        /// Determines if a type is nullable
        /// </summary>
        private static bool IsNullableType(Type type)
        {
            return !type.IsValueType || Nullable.GetUnderlyingType(type) != null;
        }

        private static bool TableExists(DbConnection connection, string tableName)
        {
            var wasClosed = connection.State != ConnectionState.Open;
            if (wasClosed)
                connection.Open();
            try
            {
                using var command = connection.CreateCommand();
                command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = @table";
                AddParameter(command, "@table", tableName);
                return Convert.ToInt32(command.ExecuteScalar()) > 0;
            }
            finally
            {
                if (wasClosed)
                    connection.Close();
            }
        }

        private static TableSnapshot? GetTableSnapshot(DbConnection connection, string tableName)
        {
            var wasClosed = connection.State != ConnectionState.Open;
            if (wasClosed)
                connection.Open();
            try
            {
                if (!TableExists(connection, tableName))
                    return null;

                // PRAGMA statements don't accept bound parameters in SQLite's own grammar, so
                // the (reflection-derived, not user-supplied) table name is inlined as an
                // escaped string literal instead.
                var escapedTableName = tableName.Replace("'", "''");

                var columns = new List<ColumnSnapshot>();
                using (var command = connection.CreateCommand())
                {
                    command.CommandText = $"PRAGMA table_info('{escapedTableName}')";
                    using var reader = command.ExecuteReader();
                    while (reader.Read())
                    {
                        columns.Add(new ColumnSnapshot(
                            Name: reader.GetString(reader.GetOrdinal("name")),
                            SqlType: reader.GetString(reader.GetOrdinal("type")),
                            IsNullable: reader.GetInt32(reader.GetOrdinal("notnull")) == 0));
                    }
                }

                var indexNames = new List<string>();
                using (var command = connection.CreateCommand())
                {
                    command.CommandText = $"PRAGMA index_list('{escapedTableName}')";
                    using var reader = command.ExecuteReader();
                    while (reader.Read())
                    {
                        // "pk" is the implicit index SQLite creates to back the PRIMARY KEY
                        // constraint, not a user-defined index - excluded the same way the
                        // MsSql generator excludes is_primary_key indexes.
                        if (reader.GetString(reader.GetOrdinal("origin")) == "pk")
                            continue;
                        indexNames.Add(reader.GetString(reader.GetOrdinal("name")));
                    }
                }

                return new TableSnapshot(columns, indexNames);
            }
            finally
            {
                if (wasClosed)
                    connection.Close();
            }
        }

        private static void AddParameter(DbCommand command, string name, string value)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }

        private record IndexDefinition(
            string Name,
            string[] Columns,
            bool Unique,
            bool Descending,
            string? FilterSql);

        private record ColumnSnapshot(string Name, string SqlType, bool IsNullable);

        private record TableSnapshot(List<ColumnSnapshot> Columns, List<string> IndexNames);
    }

}
