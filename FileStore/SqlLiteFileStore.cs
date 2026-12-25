using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Gears.Data.SqlLite;

/// <summary>
/// The SQLite file store. SQLite has no native file storage, so files are kept as a
/// <see cref="FileRecord"/>, a <see cref="StorageItem"/> and chunked <see cref="DataChunk"/> blobs
/// (see <see cref="EFCoreChunkedFileStorage"/>), in the same database file as the data source it
/// is opened alongside.
/// </summary>
[DataSourceProvider(DataSourceProvider.SqlLite)]
public class SqlLiteFileStore : SqlLiteDataSource<SqlLiteFileStore, IFileStorage>, IFileStore
{
    private readonly EFCoreChunkedFileStorage _storage;

    /// <summary>
    /// Initializes a new instance of the <see cref="SqlLiteFileStore"/> class.
    /// </summary>
    /// <param name="settings">The database settings; <see cref="DataSourceSettings.FileStorage"/> controls chunking.</param>
    /// <param name="options">The EF Core context options.</param>
    /// <param name="logger">The logger used by the file store.</param>
    public SqlLiteFileStore(DatabaseSettings settings, DbContextOptions options, ILogger logger) : base(settings, options, logger)
    {
        _storage = new EFCoreChunkedFileStorage(this, settings.FileStorage, logger);
    }

    /// <inheritdoc/>
    public virtual FileRecord Upload(FileRecord fileRecord) => _storage.Upload(fileRecord);

    /// <inheritdoc/>
    public virtual FileRecord Download(Key id) => _storage.Download(id);

    /// <inheritdoc/>
    public virtual void DeleteFile(Key id) => _storage.DeleteFile(id);

    /// <inheritdoc/>
    public virtual FileRecord UpdateFile(FileRecord record, bool replaceExisting = true) => _storage.UpdateFile(record, replaceExisting);

    /// <inheritdoc/>
    public virtual Task<FileRecord> UploadAsync(FileRecord fileRecord, CancellationToken token = default) => _storage.UploadAsync(fileRecord, token);

    /// <inheritdoc/>
    public virtual Task<FileRecord> DownloadAsync(Key id, CancellationToken token = default) => _storage.DownloadAsync(id, token);

    /// <inheritdoc/>
    public virtual Task DeleteFileAsysnc(Key id, CancellationToken token = default) => _storage.DeleteFileAsync(id, token);

    /// <inheritdoc/>
    public virtual Task<FileRecord> UpdateFileAsync(FileRecord fileRecord, bool replaceExisting = true, CancellationToken token = default)
        => _storage.UpdateFileAsync(fileRecord, replaceExisting, token);

    /// <inheritdoc/>
    public IFileContentStore Content => _storage;
}
