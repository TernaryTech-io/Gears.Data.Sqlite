using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Gears.Data.SqlLite;

/// <summary>
/// The base data source provider for SQLite data sources.
/// </summary>
/// <typeparam name="TData">The SQLite data source type operations are delegated to.</typeparam>
/// <typeparam name="TRecord">The record interface (or base type) served by this provider.</typeparam>
[DataSourceProvider(DataSourceProvider.SqlLite)]
public abstract class SqlLiteProvider<TData, TRecord> : DataSourceProvider<TData, TRecord, Key>
    where TRecord : IRecord
    where TData : DbContext, IDatabaseSource<TRecord, Key>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="SqlLiteProvider{TData, TRecord}"/> class.
    /// </summary>
    /// <param name="logger">The logger used by the provider.</param>
    /// <param name="contextFactory">The factory used to open data source instances.</param>
    public SqlLiteProvider(ILogger logger, IDataSourceFactory contextFactory) : base(logger, contextFactory)
    {
    }

    /// <summary>Opens a <see cref="SqlLiteFileStore"/> on the same database file as the data source.</summary>
    /// <inheritdoc/>
    public override IFileStore OpenFileStore()
    {
        Logger.LogTrace("Opening the SQLite file store for {Provider}.", GetType().Name);
        return ProviderFactory.OpenFileStore(typeof(SqlLiteFileStore));
    }
}
