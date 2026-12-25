using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Gears.Data.SqlLite;

/// <summary>
/// Creates SQLite data sources.
/// </summary>
public class SqlLiteDataSourceFactory : EFCoreDataSourceFactory
{
    /// <summary>
    /// Initializes a new instance of the <see cref="SqlLiteDataSourceFactory"/> class. Warns once
    /// when the connection string enables the shared cache, which Microsoft.Data.Sqlite
    /// discourages (it serializes access and is incompatible with WAL mode's concurrency).
    /// </summary>
    /// <param name="sp">The service provider used to resolve dependencies.</param>
    /// <param name="options">The SQLite provider options.</param>
    /// <param name="logFactory">The logger factory used to create loggers.</param>
    public SqlLiteDataSourceFactory(IServiceProvider sp, SqlLiteDataSourceOptions options, ILoggerFactory logFactory)
        : base(sp, options, logFactory)
    {
        try
        {            
            var connection = new SqliteConnectionStringBuilder(options.Settings.ConnectionString);
            if (connection.Cache == SqliteCacheMode.Shared)
                Logger.LogWarning("The SQLite connection string for {DataSource} sets Cache=Shared, which Microsoft.Data.Sqlite discourages; remove it unless you need it.", connection.DataSource);
            Logger.LogDebug("SQLite factory ready for {DataSource} (pooling: {Pooling}, mode: {Mode}).", connection.DataSource, connection.Pooling, connection.Mode);
        }
        catch (ArgumentException ex)
        {
            Logger.LogWarning(ex, "The SQLite connection string could not be parsed.");
        }
    }
}
