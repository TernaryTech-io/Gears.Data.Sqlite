using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System.Reflection;

namespace Gears.Data.Sqlite;

/// <summary>
/// Registration helpers for the SQLite provider. Each overload registers the data source,
/// provider, factory and builder for a record interface; they differ only in where the settings
/// come from (configured in code, an instance, or configuration).
/// </summary>
/// <remarks>
/// The <see cref="DbContextOptionsBuilder"/> is first configured by <see cref="ApplyDefaults"/>
/// (<c>UseSqlite</c> with the settings' timeout, batch size and migrations assembly); the
/// optional provider action runs afterwards to add to or override it.
/// </remarks>
public static class SqliteBuilderExtensions
{
    #region Configured in code
    /// <summary>Registers a SQLite data source for <typeparamref name="TInterface"/>, configuring its settings in code.</summary>
    /// <typeparam name="TInterface">The record interface served by the data source.</typeparam>
    /// <param name="services">The service collection.</param>
    /// <param name="configureSettings">Configures the data source's settings.</param>
    /// <param name="configureProvider">Optionally adds to or overrides the <see cref="DbContextOptionsBuilder"/>.</param>
    /// <returns>The same service collection, for chaining.</returns>
    /// <exception cref="TernaryDataSettingsException">The settings have validation errors.</exception>
    public static IServiceCollection UseSqliteDataSource<TInterface>(this IServiceCollection services,
        Action<DatabaseSettings> configureSettings, Action<DatabaseSettings, DbContextOptionsBuilder>? configureProvider = null)
        where TInterface : class, IRecord
        => services.UseSqliteDataSource(typeof(TInterface), DependenctInjectionExtentions.CreateSettings(configureSettings), configureProvider);

    /// <inheritdoc cref="UseSqliteDataSource{TInterface}(IServiceCollection, Action{DatabaseSettings}, Action{DatabaseSettings, DbContextOptionsBuilder}?)"/>
    public static IServiceCollection UseSqliteDataSource<TInterface>(this IServiceCollection services,
        Action<DatabaseSettings> configureSettings, Action<DbContextOptionsBuilder> configureOptions)
        where TInterface : class, IRecord
        => services.UseSqliteDataSource<TInterface>(configureSettings, DependenctInjectionExtentions.Adapt(configureOptions));

    /// <inheritdoc cref="UseSqliteDataSource{TInterface}(IServiceCollection, Action{DatabaseSettings}, Action{DatabaseSettings, DbContextOptionsBuilder}?)"/>
    public static IServiceCollection UseSqliteDataSource(this IServiceCollection services, Type interfaceType,
        Action<DatabaseSettings> configureSettings, Action<DatabaseSettings, DbContextOptionsBuilder>? configureProvider = null)
        => services.UseSqliteDataSource(interfaceType, DependenctInjectionExtentions.CreateSettings(configureSettings), configureProvider);
    #endregion

    #region Settings instance
    /// <summary>Registers a SQLite data source for <typeparamref name="TInterface"/> using existing settings.</summary>
    /// <typeparam name="TInterface">The record interface served by the data source.</typeparam>
    /// <param name="services">The service collection.</param>
    /// <param name="settings">The data source's settings.</param>
    /// <param name="configureProvider">Optionally adds to or overrides the <see cref="DbContextOptionsBuilder"/>.</param>
    /// <returns>The same service collection, for chaining.</returns>
    /// <exception cref="TernaryDataSettingsException">The settings have validation errors.</exception>
    public static IServiceCollection UseSqliteDataSource<TInterface>(this IServiceCollection services,
        DatabaseSettings settings, Action<DatabaseSettings, DbContextOptionsBuilder>? configureProvider = null)
        where TInterface : class, IRecord
        => services.UseSqliteDataSource(typeof(TInterface), settings, configureProvider);

    /// <inheritdoc cref="UseSqliteDataSource{TInterface}(IServiceCollection, DatabaseSettings, Action{DatabaseSettings, DbContextOptionsBuilder}?)"/>
    public static IServiceCollection UseSqliteDataSource<TInterface>(this IServiceCollection services,
        DatabaseSettings settings, Action<DbContextOptionsBuilder> configureOptions)
        where TInterface : class, IRecord
        => services.UseSqliteDataSource(typeof(TInterface), settings, DependenctInjectionExtentions.Adapt(configureOptions));

    /// <inheritdoc cref="UseSqliteDataSource{TInterface}(IServiceCollection, DatabaseSettings, Action{DatabaseSettings, DbContextOptionsBuilder}?)"/>
    public static IServiceCollection UseSqliteDataSource(this IServiceCollection services, Type interfaceType,
        DatabaseSettings settings, Action<DatabaseSettings, DbContextOptionsBuilder>? configureProvider = null)
        => services.AddDataSource<SqliteDataSourceOptions, DbContextOptionsBuilder>(
            interfaceType, DataSourceProvider.Sqlite, settings, ApplyDefaults, configureProvider);
    #endregion

    #region Configuration
    /// <summary>
    /// Registers a SQLite data source for <typeparamref name="TInterface"/> using the settings
    /// named <paramref name="name"/> in the <c>TernaryData:DataSources</c> configuration section.
    /// </summary>
    /// <typeparam name="TInterface">The record interface served by the data source.</typeparam>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">The configuration root (or the <c>TernaryData</c> section).</param>
    /// <param name="name">The data source's name under <c>DataSources</c>.</param>
    /// <param name="configureProvider">Optionally adds to or overrides the <see cref="DbContextOptionsBuilder"/>.</param>
    /// <returns>The same service collection, for chaining.</returns>
    /// <exception cref="KeyNotFoundException">No data source has that name.</exception>
    /// <exception cref="TernaryDataSettingsException">The settings have validation errors.</exception>
    public static IServiceCollection UseSqliteDataSource<TInterface>(this IServiceCollection services,
        IConfiguration configuration, string name, Action<DatabaseSettings, DbContextOptionsBuilder>? configureProvider = null)
        where TInterface : class, IRecord
        => services.UseSqliteDataSource(typeof(TInterface), DependenctInjectionExtentions.ReadSettings(configuration, name), configureProvider);

    /// <inheritdoc cref="UseSqliteDataSource{TInterface}(IServiceCollection, IConfiguration, string, Action{DatabaseSettings, DbContextOptionsBuilder}?)"/>
    public static IServiceCollection UseSqliteDataSource<TInterface>(this IServiceCollection services,
        IConfiguration configuration, string name, Action<DbContextOptionsBuilder> configureOptions)
        where TInterface : class, IRecord
        => services.UseSqliteDataSource<TInterface>(configuration, name, DependenctInjectionExtentions.Adapt(configureOptions));

    /// <inheritdoc cref="UseSqliteDataSource{TInterface}(IServiceCollection, IConfiguration, string, Action{DatabaseSettings, DbContextOptionsBuilder}?)"/>
    public static IServiceCollection UseSqliteDataSource(this IServiceCollection services, Type interfaceType,
        IConfiguration configuration, string name, Action<DatabaseSettings, DbContextOptionsBuilder>? configureProvider = null)
        => services.UseSqliteDataSource(interfaceType, DependenctInjectionExtentions.ReadSettings(configuration, name), configureProvider);
    #endregion

    /// <summary>
    /// Applies the settings to a <see cref="DbContextOptionsBuilder"/>: <c>UseSqlite</c> with the
    /// connection string, command timeout, max batch size and migrations assembly.
    /// </summary>
    public static void ApplyDefaults(DatabaseSettings settings, DbContextOptionsBuilder options)
    {
        options.UseSqlite(settings.ConnectionString, sqlite =>
        {
            sqlite.CommandTimeout(settings.ExecutionTimeout);
            sqlite.MaxBatchSize(settings.MaxBatchSize);
            if (!string.IsNullOrWhiteSpace(settings.Migrations.Assembly))
                sqlite.MigrationsAssembly(settings.Migrations.Assembly);
        });
    }

    /// <summary>
    /// Gets the property's <see cref="DbIndexAttribute"/>.
    /// </summary>
    /// <exception cref="Exception">The property has no <see cref="DbIndexAttribute"/>.</exception>
    internal static DbIndexAttribute Index(this PropertyInfo _this)
        => _this.GetCustomAttribute<DbIndexAttribute>() ?? throw new Exception("Index Attribute cannot be null when calling this method");
}
