using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Gears.Data.SqlLite;

/// <summary>
/// Creates, deletes and migrates the SQLite database behind a data source. The database is a
/// single file, so deleting it deletes the file (and its <c>-wal</c>/<c>-shm</c>/<c>-journal</c>
/// companions). Several data sources may share one file: <see cref="CreateTables"/> only adds
/// the tables that are missing, and <see cref="DeleteTables"/> only drops the data source's own.
/// SQLite has no schemas, so the schema operations map onto the table operations.
/// </summary>
/// <typeparam name="TData">The SQLite data source type.</typeparam>
[DataSourceProvider(DataSourceProvider.SqlLite)]
public partial class SqlLiteDataSourceBuilder<TData> : EFCoreDataSourceBuilder<TData>
    where TData : DbContext, IDatabaseSource
{
    private const int DeleteAttempts = 3;
    private static readonly TimeSpan DeleteRetryDelay = TimeSpan.FromMilliseconds(100);
    private static readonly string[] CompanionFileSuffixes = ["-wal", "-shm", "-journal"];

    /// <summary>
    /// Initializes a new instance of the <see cref="SqlLiteDataSourceBuilder{TData}"/> class.
    /// </summary>
    /// <param name="logger">The logger used by the builder.</param>
    /// <param name="contextFactory">The factory used to open data source instances.</param>
    public SqlLiteDataSourceBuilder(ILogger<SqlLiteDataSourceBuilder<TData>> logger, SqlLiteDataSourceFactory contextFactory)
        : base(logger, contextFactory)
    {
    }

    /// <summary>
    /// The full path of the database file, or <see langword="null"/> for an in-memory database.
    /// Relative paths resolve against the current directory and <c>|DataDirectory|</c> is
    /// expanded, as Microsoft.Data.Sqlite does.
    /// </summary>
    public string? DatabaseFilePath
    {
        get
        {
            var builder = new SqliteConnectionStringBuilder(Settings.ConnectionString);
            var dataSource = builder.DataSource;
            if (builder.Mode == SqliteOpenMode.Memory || string.IsNullOrWhiteSpace(dataSource)
                || dataSource.Equals(":memory:", StringComparison.OrdinalIgnoreCase))
                return null;
            const string dataDirectory = "|DataDirectory|";
            if (dataSource.StartsWith(dataDirectory, StringComparison.OrdinalIgnoreCase))
            {
                var root = AppDomain.CurrentDomain.GetData("DataDirectory") as string ?? AppContext.BaseDirectory;
                dataSource = Path.Combine(root, dataSource[dataDirectory.Length..].TrimStart('\\', '/'));
            }
            return Path.GetFullPath(dataSource);
        }
    }

    /// <summary>
    /// Creates the folder holding the database file when it doesn't exist, then creates the
    /// database as <see cref="EFCoreDataSourceBuilder{TData}.CreateDatabase"/> does: when the file
    /// already exists, only its missing tables are added.
    /// </summary>
    /// <inheritdoc/>
    public override BuildResult CreateDatabase(bool dropIfExists)
    {
        var sw = Stopwatch.StartNew();
        var path = DatabaseFilePath;
        if (path != null)
        {
            var folder = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(folder) && !Directory.Exists(folder))
            {
                Directory.CreateDirectory(folder);
                Logger.LogDebug("Created folder {Folder} for the SQLite database.", folder);
            }
        }
        var result = base.CreateDatabase(dropIfExists);
        if (result.Status == BuildResultStatus.Succeeded)
            Logger.LogInformation("Created SQLite database for {DataSource} at {Path} in {ElapsedMs:F1} ms.", typeof(TData).Name, path ?? ":memory:", sw.Elapsed.TotalMilliseconds);
        return result;
    }

    /// <summary>
    /// Deletes the database file and its <c>-wal</c>, <c>-shm</c> and <c>-journal</c> files,
    /// after releasing pooled connections. Locked files are retried briefly. Refused unless
    /// <see cref="DatabaseSettings.AllowsDestructiveChanges"/>. An in-memory database has nothing
    /// to delete.
    /// </summary>
    /// <returns>A success when no database file remains.</returns>
    public override BuildResult DeleteDatabase()
    {
        if (!Settings.AllowsDestructiveChanges)
            return Refuse(DeleteRefusedMessage);
        var sw = Stopwatch.StartNew();
        string? path;
        try
        {
            path = DatabaseFilePath;
        }
        catch (Exception ex)
        {
            return Fail(ex, $"Failed to resolve the SQLite database file for {typeof(TData).Name}.");
        }
        if (path == null)
        {
            Logger.LogDebug("{DataSource} is an in-memory SQLite database; there is no file to delete.", typeof(TData).Name);
            return BuildResult.NoChanges($"{typeof(TData).Name} is an in-memory SQLite database; there is no file to delete.");
        }

        // Pooled connections keep the file open (and locked on Windows) after the contexts using
        // them are disposed.
        ClearPool();
        int deleted = 0;
        foreach (var file in CompanionFileSuffixes.Select(s => path + s).Prepend(path))
        {
            if (!File.Exists(file))
                continue;
            if (TryDeleteFile(file) is { } failure)
                return failure;
            deleted++;
        }
        if (deleted == 0)
        {
            Logger.LogDebug("SQLite database {Path} did not exist; nothing to delete.", path);
            return BuildResult.NoChanges($"The SQLite database {path} didn't exist; there was nothing to delete.");
        }
        Logger.LogInformation("Deleted SQLite database {Path} ({Files} files) in {ElapsedMs:F1} ms.", path, deleted, sw.Elapsed.TotalMilliseconds);
        return BuildResult.Success($"Deleted the SQLite database {path} ({deleted} files).");
    }

    /// <summary>
    /// Releases the pooled connections to this data source's file. Only its own pool:
    /// <see cref="SqliteConnection.ClearAllPools"/> would close every other SQLite database's
    /// connections in the process, such as another project's.
    /// </summary>
    private void ClearPool()
    {
        using var own = new SqliteConnection(Settings.ConnectionString);
        SqliteConnection.ClearPool(own);
    }

    /// <summary>Deletes <paramref name="file"/>, retrying while it's locked; <see langword="null"/> on success, otherwise the failure.</summary>
    private BuildResult? TryDeleteFile(string file)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                File.Delete(file);
                return null;
            }
            catch (IOException ex) when (attempt < DeleteAttempts)
            {
                Logger.LogWarning("Deleting {File} failed (attempt {Attempt} of {Attempts}): {Message}. Retrying.", file, attempt, DeleteAttempts, ex.Message);
                Thread.Sleep(DeleteRetryDelay * attempt);
                ClearPool();
            }
            catch (Exception ex)
            {
                return Fail(ex, $"Failed to delete the SQLite database file {file}. Is it open in another process?");
            }
        }
    }

    /// <summary>
    /// Creates the data source's tables, indexes and triggers that don't exist yet, leaving
    /// existing ones (including other data sources' tables in the same file) untouched.
    /// </summary>
    /// <inheritdoc/>
    public override BuildResult CreateTables()
    {
        try
        {
            var sw = Stopwatch.StartNew();
            using var db = OpenDataSource();
            var script = MakeIdempotent(db.Database.GenerateCreateScript());
            if (Logger.IsEnabled(LogLevel.Trace))
                Logger.LogTrace("Create-tables script for {DataSource}:{NewLine}{Script}", typeof(TData).Name, Environment.NewLine, script);
            long created;
            db.Database.OpenConnection();
            try
            {
                var before = CountTables(db);
                using (var transaction = db.Database.BeginTransaction())
                {
                    db.Database.ExecuteSqlRaw(script);
                    transaction.Commit();
                }
                created = CountTables(db) - before;
                Logger.LogInformation("Created {Count} missing tables for {DataSource} in {ElapsedMs:F1} ms.", created, typeof(TData).Name, sw.Elapsed.TotalMilliseconds);
            }
            finally
            {
                db.Database.CloseConnection();
            }
            return created == 0
                ? BuildResult.NoChanges($"All the tables of {typeof(TData).Name} already exist.")
                : BuildResult.Success($"Created {created} missing tables for {typeof(TData).Name}.");
        }
        catch (Exception ex)
        {
            return Fail(ex, $"Failed to create the tables of {typeof(TData).Name}.");
        }
    }

    /// <summary>
    /// Drops the tables in the data source's model (and only those), with foreign-key
    /// enforcement suspended so they can be dropped in any order. Refused for an
    /// <see cref="DataSourceMode.ExistingDatabase"/>.
    /// </summary>
    /// <inheritdoc/>
    public override BuildResult DeleteTables()
    {
        if (Settings.Mode == DataSourceMode.ExistingDatabase)
            return Refuse($"Refusing to drop tables: {typeof(TData).Name} is configured as an existing database.");
        try
        {
            var sw = Stopwatch.StartNew();
            using var db = OpenDataSource();
            var sql = db.GetService<ISqlGenerationHelper>();
            var tables = db.Model.GetEntityTypes()
                .Select(e => e.GetTableName())
                .OfType<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            db.Database.OpenConnection();
            try
            {
                // foreign_keys can't be changed inside a transaction, so switch it off first.
                var foreignKeys = db.Database.SqlQueryRaw<long>("SELECT foreign_keys AS \"Value\" FROM pragma_foreign_keys").AsEnumerable().FirstOrDefault();
                db.Database.ExecuteSqlRaw("PRAGMA foreign_keys = OFF;");
                try
                {
                    using var transaction = db.Database.BeginTransaction();
                    foreach (var table in tables)
                    {
                        // Identifiers can't be parameters; the name comes from the model and is escaped.
                        var drop = $"DROP TABLE IF EXISTS {sql.DelimitIdentifier(table)};";
                        db.Database.ExecuteSqlRaw(drop);
                        Logger.LogTrace("Dropped table {Table}.", table);
                    }
                    transaction.Commit();
                }
                finally
                {
                    if (foreignKeys != 0)
                        db.Database.ExecuteSqlRaw("PRAGMA foreign_keys = ON;");
                }
            }
            finally
            {
                db.Database.CloseConnection();
            }
            Logger.LogInformation("Dropped {Count} tables for {DataSource} in {ElapsedMs:F1} ms.", tables.Count, typeof(TData).Name, sw.Elapsed.TotalMilliseconds);
            return BuildResult.Success($"Dropped the {tables.Count} tables of {typeof(TData).Name}.");
        }
        catch (Exception ex)
        {
            return Fail(ex, $"Failed to drop the tables of {typeof(TData).Name}.");
        }
    }

    /// <summary>
    /// SQLite has no schemas, so this does nothing (<see cref="BuildResultStatus.NoChanges"/>).
    /// </summary>
    public override BuildResult CreateSchema()
    {
        Logger.LogDebug("SQLite has no schemas; CreateSchema is a no-op for {DataSource}.", typeof(TData).Name);
        return BuildResult.NoChanges(NoSchemasMessage);
    }

    /// <summary>
    /// SQLite has no schemas, so this drops the data source's tables instead (see
    /// <see cref="DeleteTables"/>). This is what <see cref="EFCoreDataSourceBuilder{TData}.CreateDatabase"/>
    /// falls back to when <see cref="ProtectionSettings.NeverDeleteDatabase"/> forbids deleting the file.
    /// </summary>
    public override BuildResult DeleteSchema()
    {
        Logger.LogDebug("SQLite has no schemas; dropping the tables of {DataSource} instead.", typeof(TData).Name);
        return DeleteTables();
    }

    /// <summary>
    /// SQLite has no schemas, so this does nothing (<see cref="BuildResultStatus.NoChanges"/>).
    /// </summary>
    public override BuildResult UpdateSchema()
        => BuildResult.NoChanges(NoSchemasMessage);

    private const string NoSchemasMessage = "SQLite doesn't support schemas, so this does nothing.";

    private static long CountTables(DbContext db)
        => db.Database.SqlQueryRaw<long>("SELECT COUNT(*) AS \"Value\" FROM sqlite_master WHERE type = 'table'").AsEnumerable().First();

    /// <summary>
    /// Rewrites EF's create script so every <c>CREATE TABLE</c>, <c>CREATE [UNIQUE] INDEX</c> and
    /// <c>CREATE TRIGGER</c> is skipped when the object already exists.
    /// </summary>
    internal static string MakeIdempotent(string script)
        => CreateStatementRegex().Replace(script, m => $"{m.Value} IF NOT EXISTS");

    [GeneratedRegex(@"\bCREATE\s+(?:UNIQUE\s+)?(?:TABLE|INDEX|TRIGGER)\b(?!\s+IF\s+NOT\s+EXISTS)", RegexOptions.IgnoreCase)]
    private static partial Regex CreateStatementRegex();
}
