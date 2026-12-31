using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Locking;
using Jellyfin.Database.Providers.Sqlite;
using MediaBrowser.Common.Configuration;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Data;

/// <summary>
/// The backup taken before migrations is made while the server holds jellyfin.db open. It has to include the rows
/// still in the write-ahead log, and it must not release the POSIX locks the open connections hold: without them,
/// another process that opens and closes the database takes itself for the only user and deletes the write-ahead
/// log and shared-memory files under the running server.
/// </summary>
public sealed class SqliteDatabaseProviderMigrationBackupTests : IDisposable
{
    private readonly string _folderName;
    private readonly string _dataPath;
    private readonly SqliteConnection _serverConnection;
    private readonly SqliteDatabaseProvider _provider;

    public SqliteDatabaseProviderMigrationBackupTests()
    {
        _folderName = "jellyfin-migration-backup-tests-" + Guid.NewGuid().ToString("N");
        _dataPath = Path.Combine(AppContext.BaseDirectory, _folderName);
        Directory.CreateDirectory(_dataPath);

        // Stands in for the server's own connection. In WAL mode it holds a shared lock on the database file from its
        // first statement until it closes. Automatic checkpoints are off, so the rows stay in the write-ahead log.
        var serverConnectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(_dataPath, "jellyfin.db"),
            Pooling = false
        }.ToString();
        _serverConnection = new SqliteConnection(serverConnectionString);
        _serverConnection.Open();
        using var command = _serverConnection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode=WAL; PRAGMA wal_autocheckpoint=0; "
            + "CREATE TABLE Items (Id INTEGER); INSERT INTO Items VALUES (1), (2), (3);";
        command.ExecuteNonQuery();

        var applicationPaths = new Mock<IApplicationPaths>();
        applicationPaths.Setup(p => p.DataPath).Returns(_dataPath);
        _provider = new SqliteDatabaseProvider(applicationPaths.Object, NullLogger<SqliteDatabaseProvider>.Instance)
        {
            DbContextFactory = ContextsOn(serverConnectionString)
        };
    }

    public void Dispose()
    {
        _serverConnection.Dispose();
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dataPath))
        {
            Directory.Delete(_dataPath, true);
        }
    }

    [Fact]
    public async Task MigrationBackupFast_RowsInWriteAheadLog_AreInTheBackup()
    {
        var key = await _provider.MigrationBackupFast(CancellationToken.None);

        Assert.Equal(3L, CountItems(Path.Combine(_dataPath, "SQLiteBackups", key + "_jellyfin.db")));
    }

    [Fact]
    public async Task MigrationBackupFast_OpenConnection_KeepsItsLock()
    {
        // The locks a process holds can only be read back through /proc.
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        Assert.True(HoldsPosixLockOnDatabase());

        await _provider.MigrationBackupFast(CancellationToken.None);

        Assert.True(HoldsPosixLockOnDatabase());
    }

    /// <summary>The provider asks its contexts where the database is, and checkpoints it through one before the copy.</summary>
    private IDbContextFactory<JellyfinDbContext> ContextsOn(string connectionString)
    {
        var options = new DbContextOptionsBuilder<JellyfinDbContext>().UseSqlite(connectionString).Options;
        JellyfinDbContext NewContext() => new(
            options,
            NullLogger<JellyfinDbContext>.Instance,
            _provider,
            new NoLockBehavior(NullLogger<NoLockBehavior>.Instance));

        var factory = new Mock<IDbContextFactory<JellyfinDbContext>>();
        factory.Setup(f => f.CreateDbContext()).Returns(NewContext);
        factory.Setup(f => f.CreateDbContextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(NewContext);
        return factory.Object;
    }

    private static long CountItems(string databasePath)
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString();
        using var connection = new SqliteConnection(connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM Items";
        return (long)command.ExecuteScalar()!;
    }

    private bool HoldsPosixLockOnDatabase()
    {
        // For every open descriptor, /proc/self/fdinfo lists the locks this process took through it.
        var suffix = Path.Combine(_folderName, "jellyfin.db");
        foreach (var descriptor in Directory.GetFileSystemEntries("/proc/self/fd"))
        {
            try
            {
                var target = new FileInfo(descriptor).LinkTarget;
                if (target is null || !target.EndsWith(suffix, StringComparison.Ordinal))
                {
                    continue;
                }

                var details = File.ReadAllText(Path.Combine("/proc/self/fdinfo", Path.GetFileName(descriptor)));
                if (details.Contains("POSIX", StringComparison.Ordinal))
                {
                    return true;
                }
            }
            catch (IOException)
            {
                // The descriptor was closed while this looked at it.
            }
        }

        return false;
    }
}
