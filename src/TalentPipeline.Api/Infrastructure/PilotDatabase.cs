using Dapper;
using Microsoft.Data.SqlClient;
using TalentPipeline.Identity;

namespace TalentPipeline.Infrastructure;

public sealed class PilotDatabase(SqlConnectionFactory connections, PilotInstitution institution)
{
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await EnsureDatabaseExistsAsync(cancellationToken);
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition("""
            DECLARE @lockResult int;
            EXEC @lockResult = sys.sp_getapplock
                @Resource = 'TalentPipeline.Migrations', @LockMode = 'Exclusive',
                @LockOwner = 'Transaction', @LockTimeout = 30000;
            IF @lockResult < 0 THROW 51000, 'Unable to acquire the pilot migration lock.', 1;

            IF OBJECT_ID(N'dbo.PilotMigrations', N'U') IS NULL
                CREATE TABLE dbo.PilotMigrations (
                    Version nvarchar(256) NOT NULL PRIMARY KEY,
                    AppliedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME()
                );
            """, transaction: transaction, cancellationToken: cancellationToken));

        var completed = (await connection.QueryAsync<string>(new CommandDefinition(
            "SELECT Version FROM dbo.PilotMigrations", transaction: transaction,
            cancellationToken: cancellationToken))).ToHashSet(StringComparer.Ordinal);
        var assembly = typeof(PilotDatabase).Assembly;
        var migrations = assembly.GetManifestResourceNames()
            .Where(name => name.Contains(".Infrastructure.Migrations.", StringComparison.Ordinal)
                && name.EndsWith(".sql", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal);
        foreach (var migration in migrations.Where(name => !completed.Contains(name)))
        {
            using var stream = assembly.GetManifestResourceStream(migration)!;
            using var reader = new StreamReader(stream);
            await connection.ExecuteAsync(new CommandDefinition(
                await reader.ReadToEndAsync(cancellationToken), transaction: transaction,
                cancellationToken: cancellationToken));
            await connection.ExecuteAsync(new CommandDefinition(
                "INSERT dbo.PilotMigrations (Version) VALUES (@migration)",
                new { migration }, transaction, cancellationToken: cancellationToken));
        }

        await connection.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.Institutions SET Name = @Name WHERE Id = @Id;
            IF @@ROWCOUNT = 0 INSERT dbo.Institutions (Id, Name) VALUES (@Id, @Name);
            """, institution, transaction, cancellationToken: cancellationToken));
        await transaction.CommitAsync(cancellationToken);
    }

    private async Task EnsureDatabaseExistsAsync(CancellationToken cancellationToken)
    {
        var settings = new SqlConnectionStringBuilder(connections.ConnectionString);
        var database = settings.InitialCatalog;
        string[] systemDatabases = ["master", "msdb", "model", "tempdb"];
        if (string.IsNullOrWhiteSpace(database) || systemDatabases.Contains(database, StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException("Choose a dedicated SQL Server database for Talent Pipeline.");

        // A pre-provisioned database can run with database-only permissions.
        try
        {
            await using var existing = await connections.OpenAsync(cancellationToken);
            return;
        }
        catch (SqlException error) when (error.Number is 4060 or 911)
        {
        }

        settings.InitialCatalog = "master";
        await using var master = new SqlConnection(settings.ConnectionString);
        await master.OpenAsync(cancellationToken);
        await master.ExecuteAsync(new CommandDefinition("""
            DECLARE @lockResult int;
            EXEC @lockResult = sys.sp_getapplock
                @Resource = @Resource, @LockMode = 'Exclusive',
                @LockOwner = 'Session', @LockTimeout = 30000;
            IF @lockResult < 0 THROW 51000, 'Unable to acquire the pilot database lock.', 1;
            BEGIN TRY
                IF DB_ID(@Database) IS NULL
                BEGIN
                    DECLARE @sql nvarchar(300) = N'CREATE DATABASE ' + QUOTENAME(@Database);
                    EXEC sys.sp_executesql @sql;
                END
            END TRY
            BEGIN CATCH
                EXEC sys.sp_releaseapplock @Resource = @Resource, @LockOwner = 'Session';
                THROW;
            END CATCH
            EXEC sys.sp_releaseapplock @Resource = @Resource, @LockOwner = 'Session';
            """, new { Database = database, Resource = "TalentPipeline.Create." + database.ToUpperInvariant() },
            cancellationToken: cancellationToken));

        // The failed probe above put the database's connection pool into its blocking period, which replays the
        // "cannot open database" error for several seconds. Clear it so the first real connection succeeds.
        await using var probe = new SqlConnection(connections.ConnectionString);
        SqlConnection.ClearPool(probe);
    }
}
