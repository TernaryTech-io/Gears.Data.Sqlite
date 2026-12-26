# Gears.Data.Sqlite

SQLite provider for Gears.Framework, built on Entity Framework Core (`Microsoft.EntityFrameworkCore.Sqlite`).

## Usage

Derive a data source and a provider for your record interface:

```csharp
public class CustomerDb : SqliteDataSource<CustomerDb, ICustomerRecord>
{
    public CustomerDb(DatabaseSettings settings, DbContextOptions options, ILogger logger)
        : base(settings, options, logger) { }
}

public class CustomerProvider : SqliteProvider<CustomerDb, ICustomerRecord>
{
    public CustomerProvider(ILogger<CustomerProvider> logger, SqliteDataSourceFactory factory)
        : base(logger, factory) { }
}
```

Then register them:

```csharp
services.UseSqliteDataSource<ICustomerRecord>(s => s
    .UseConnection("Data Source=data/customers.db")
    .UseCasing(table: CasingOption.SnakeCase, column: CasingOption.SnakeCase));

// or from appsettings.json (TernaryData:DataSources:Customers):
services.UseSqliteDataSource<ICustomerRecord>(configuration, "Customers");
```

`UseSqlite` is applied for you with the settings' connection string, `ExecutionTimeout` (command timeout), `MaxBatchSize` and `Migrations.Assembly`. Pass a final `options => ...` argument to add logging or other `DbContextOptionsBuilder` configuration. See the [Gears.Framework data guide](https://github.com/TernaryTech-io/Gears.Framework/blob/main/docs/gears-data.md) for every setting.

`ICustomerRecord` is your record interface (extending `IRecord`). Concrete record types implementing it are discovered and mapped automatically from the `Db*` attributes in Gears.Framework when `AutoConfigure` is on.

The connection string must include `Data Source`. The data source is read-only when it includes `Mode=ReadOnly` or `Read Only=true`. Avoid `Cache=Shared`: Microsoft.Data.Sqlite discourages it, and the factory logs a warning when it's set.

## File storage

`provider.Upload(file)` / `Download(id)` store files through `SqliteFileStore` in the same database file, as 255 KiB blob chunks by default (`FileStorage.ChunkSize`; see the [Gears.Framework data guide](https://github.com/TernaryTech-io/Gears.Framework/blob/main/docs/gears-data.md)). Measured on a dev machine (net10.0):

| File | Upload | Download |
| --- | --- | --- |
| 3.5 MB | ~22 ms | ~10 ms |
| 50 MB | ~620 ms | ~100 ms |

Chunks of 64 KiB–1 MiB perform similarly. Very small chunks are slow: 1 KiB chunks take ~18× longer for a 3.5 MB file.

## Mapping

- `Id` is the primary key, stored as a 12-byte blob. Other `Key` properties are stored the same way.
- `[DbHasOne]` / `[DbHasMany]` become foreign-key (or many-to-many) relationships. On net10.0, `[DbHasMany(StoreAsCollection = true)]` stores the collection inline instead.
- `[DbOwnsOne]` is an EF owned type, table-split into the owner's table. `[DbOwnsMany]` is an owned collection in its own table, keyed by an auto-increment `Id`.
- Inserting a graph adds the new (unkeyed) entities and references existing (keyed) ones, such as a parent loaded in another context, instead of inserting them again.
- `[DbIndex]` creates single or composite (`GroupId`) indexes with `Unique`, `IsDecendng`, `Name` and `FilterSql`.
- SQLite has no schemas, so `DbTableAttribute.Schema`, `Settings.Schema` and `Protection.ProtectedSchemas` are ignored.
- The `[DbVersion]` property is excluded from the model; row versions are emulated with [`Dorssel.EntityFrameworkCore.Sqlite.Timestamp`](https://www.nuget.org/packages/Dorssel.EntityFrameworkCore.Sqlite.Timestamp).

## Building the database

`SqliteDataSourceBuilder<TData>` creates and deletes the database file, creates tables, and manages EF Core migrations (`CreateMigration`, `ApplyMigrations`, `ListMigrations`, `DeleteMigration`, `GenerateMigrationScript`; idempotent scripts aren't supported on SQLite).

- `CreateDatabase` creates the file's folder if needed. When the file already exists, it adds only the missing tables.
- `DeleteDatabase` releases pooled connections, then deletes the file and its `-wal`/`-shm`/`-journal` companions, retrying briefly if Windows reports the file locked. EF creates SQLite databases in WAL mode, so pooled connections keep those files open. If the file can't be deleted (for example, it's open in another program), the method logs an error and returns `false`. It never reports success when the file is still there.
- `CreateTables` / `DeleteTables` work on the data source's own tables only. Several data sources can share one file (for example, your records and the file store) and be created in any order.
- SQLite has no schemas: `CreateSchema` is a no-op and `DeleteSchema` drops the data source's tables. That's what `CreateDatabase(dropIfExists: true)` does when `Protection.NeverDeleteDatabase` is set.
- `ExistingDatabase` mode refuses every drop.

For early development, `SqliteScriptGenerator.SqlTableGenerator` generates CREATE and ALTER TABLE scripts straight from the attributes. Column type or nullability changes are emitted as a full table rebuild, since SQLite has no `ALTER COLUMN`.

## Part of Gears.Framework

This library is one piece of [Gears.Framework](https://github.com/TernaryTech-io/Gears.Framework), a framework that simplifies working with data from multiple sources (files, databases and APIs) behind one CRUD-style API (`Fetch`, `Insert`, `Update`, `Upsert`, `Delete`, `AsQueryable`) with attribute-driven auto-configuration.

Targets `net10.0`. Early and actively evolving; APIs may change.

## License

See [LICENSE](https://github.com/TernaryTech-io/Gears.Data.Sqlite/blob/main/LICENSE).
