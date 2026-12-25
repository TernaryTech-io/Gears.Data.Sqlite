namespace Gears.Data.SqlLite;

/// <summary>
/// A SQLite connection string, e.g. <c>Data Source=data/app.db;Mode=ReadOnly</c>.
/// </summary>
/// <remarks>
/// <c>Data Source</c> is required. The file is read-only when <c>Mode=ReadOnly</c> is set, or
/// when <c>Read Only</c> is present with any value other than <c>false</c>.
/// </remarks>
public class SqlLiteConnectionString : FileConnectionString
{
    private bool _readonly;
    private string _filePath = string.Empty;

    /// <summary>
    /// Initializes a new instance of the <see cref="SqlLiteConnectionString"/> class.
    /// </summary>
    /// <param name="connectionString">The connection string to parse.</param>
    /// <exception cref="Exception">The connection string has no <c>Data Source</c>.</exception>
    public SqlLiteConnectionString(string connectionString) : base(connectionString)
    {
    }

    /// <inheritdoc/>
    public override bool IsReadOnly => _readonly;

    /// <inheritdoc/>
    public override FileInfo File => new(_filePath);

    /// <inheritdoc/>
    protected override void ParseConnenctionString()
    {
        base.ParseConnenctionString();
        if (!ValuePairs.TryGetValue("Data Source", out var filePath))
            throw new Exception("No 'Data Source' element is present in the connection string.");
        _filePath = filePath;
        if (ValuePairs.TryGetValue("Read Only", out var readOnly))
            _readonly = !bool.TryParse(readOnly, out var isReadOnly) || isReadOnly;
        if (ValuePairs.TryGetValue("Mode", out var mode) && mode.Equals("ReadOnly", StringComparison.OrdinalIgnoreCase))
            _readonly = true;
    }
}
