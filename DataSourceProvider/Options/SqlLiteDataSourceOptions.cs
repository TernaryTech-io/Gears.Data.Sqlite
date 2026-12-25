using Microsoft.EntityFrameworkCore;

namespace Gears.Data.SqlLite;

/// <summary>
/// SQLite provider options: database settings plus the action that configures the
/// <see cref="DbContextOptionsBuilder"/> (e.g. calling <c>UseSqlite</c>).
/// </summary>
public class SqlLiteDataSourceOptions : EntityFrameworkProviderOptions<DbContextOptionsBuilder>
{
}
