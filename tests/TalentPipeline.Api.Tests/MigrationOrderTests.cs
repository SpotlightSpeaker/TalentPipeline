using Dapper;
using Microsoft.Data.SqlClient;

namespace TalentPipeline.Api.Tests;

// Migrations are numbered by ticket, so a database created before some tickets merged has lower-numbered scripts
// still to apply after higher ones. The runner applies every script not yet recorded, in name order; this proves
// the result matches a database built from scratch.
public sealed class MigrationOrderTests
{
    // The scripts on main at cf2462f, the first pilot checkpoint.
    private static readonly string[] CheckpointScripts =
    [
        "001_Identity.sql", "003_MentorProfiles.sql", "004_MenteeProfiles.sql", "005_MentorRankings.sql",
        "009_Events.sql", "011_EventAttendance.sql", "014_Opportunities.sql"
    ];

    [Fact]
    public async Task A_database_from_the_first_checkpoint_upgrades_to_the_same_schema_as_a_fresh_database()
    {
        await using var fresh = new PilotApplication();
        _ = fresh.Services;
        var upgraded = NewConnectionString();
        try
        {
            await CreateCheckpointDatabaseAsync(upgraded);
            await using (var application = new PilotApplication(upgraded, []))
                _ = application.Services;

            var expected = await SchemaAsync(fresh.ConnectionString!);
            var actual = await SchemaAsync(upgraded);
            Assert.Equal(expected.Length, actual.Length);
            Assert.Equal(expected, actual);
            Assert.Contains(expected, line => line.StartsWith("migration ", StringComparison.Ordinal)
                && line.EndsWith("030_CaseRankingRequests.sql", StringComparison.Ordinal));
        }
        finally
        {
            await DropAsync(upgraded);
        }
    }

    private static async Task CreateCheckpointDatabaseAsync(string connectionString)
    {
        var target = new SqlConnectionStringBuilder(connectionString);
        var master = new SqlConnectionStringBuilder(connectionString) { InitialCatalog = "master" };
        await using (var server = new SqlConnection(master.ConnectionString))
        {
            await server.OpenAsync();
            await server.ExecuteAsync($"CREATE DATABASE [{target.InitialCatalog}]");
        }

        var assembly = typeof(Program).Assembly;
        var scripts = assembly.GetManifestResourceNames()
            .Where(name => name.Contains(".Infrastructure.Migrations.", StringComparison.Ordinal)
                && CheckpointScripts.Any(script => name.EndsWith("." + script, StringComparison.Ordinal)))
            .Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(CheckpointScripts.Length, scripts.Length);

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await connection.ExecuteAsync("""
            CREATE TABLE dbo.PilotMigrations (
                Version nvarchar(256) NOT NULL PRIMARY KEY,
                AppliedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME()
            );
            """);
        foreach (var script in scripts)
        {
            await using var stream = assembly.GetManifestResourceStream(script)!;
            using var reader = new StreamReader(stream);
            await connection.ExecuteAsync(await reader.ReadToEndAsync());
            await connection.ExecuteAsync("INSERT dbo.PilotMigrations (Version) VALUES (@script)", new { script });
        }
    }

    // Tables, columns, keys, constraints, indexes, applied migrations, and seeded scoring versions, ignoring
    // column order and generated names (which a fresh database and an upgraded one share anyway).
    private static async Task<string[]> SchemaAsync(string connectionString)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        var lines = await connection.QueryAsync<string>("""
            SELECT CONCAT('column ', t.name, '.', c.name, ' ', ty.name, '(', c.max_length, ',', c.precision, ',', c.scale,
                ') ', IIF(c.is_nullable = 1, 'null', 'not null'), IIF(c.is_identity = 1, ' identity', ''))
            FROM sys.tables t JOIN sys.columns c ON c.object_id = t.object_id
            JOIN sys.types ty ON ty.user_type_id = c.user_type_id
            WHERE SCHEMA_NAME(t.schema_id) = 'dbo'
            UNION ALL
            SELECT CONCAT('check ', OBJECT_NAME(k.parent_object_id), '.', k.name, ' ', k.definition)
            FROM sys.check_constraints k WHERE SCHEMA_NAME(k.schema_id) = 'dbo'
            UNION ALL
            SELECT CONCAT('default ', OBJECT_NAME(d.parent_object_id), '.', COL_NAME(d.parent_object_id, d.parent_column_id),
                ' ', d.definition)
            FROM sys.default_constraints d WHERE SCHEMA_NAME(d.schema_id) = 'dbo'
            UNION ALL
            SELECT CONCAT('foreign key ', OBJECT_NAME(f.parent_object_id), ' (',
                STRING_AGG(COL_NAME(fc.parent_object_id, fc.parent_column_id), ',') WITHIN GROUP (ORDER BY fc.constraint_column_id),
                ') -> ', OBJECT_NAME(f.referenced_object_id), ' (',
                STRING_AGG(COL_NAME(fc.referenced_object_id, fc.referenced_column_id), ',') WITHIN GROUP (ORDER BY fc.constraint_column_id),
                ')')
            FROM sys.foreign_keys f JOIN sys.foreign_key_columns fc ON fc.constraint_object_id = f.object_id
            WHERE SCHEMA_NAME(f.schema_id) = 'dbo'
            GROUP BY f.object_id, f.parent_object_id, f.referenced_object_id
            UNION ALL
            SELECT CONCAT('index ', OBJECT_NAME(i.object_id), IIF(i.is_primary_key = 1, ' primary key', ''),
                IIF(i.is_unique = 1, ' unique', ''), ' (',
                STRING_AGG(CONCAT(COL_NAME(ic.object_id, ic.column_id), IIF(ic.is_included_column = 1, ' include', '')), ',')
                    WITHIN GROUP (ORDER BY ic.is_included_column, ic.key_ordinal, ic.column_id),
                ') ', i.filter_definition)
            FROM sys.indexes i JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
            WHERE OBJECTPROPERTY(i.object_id, 'IsUserTable') = 1 AND SCHEMA_NAME(OBJECTPROPERTY(i.object_id, 'SchemaId')) = 'dbo'
                AND OBJECT_SCHEMA_NAME(i.object_id) = 'dbo'
            GROUP BY i.object_id, i.index_id, i.is_primary_key, i.is_unique, i.filter_definition
            UNION ALL
            SELECT CONCAT('migration ', Version) FROM dbo.PilotMigrations
            UNION ALL
            SELECT CONCAT('scoring version ', Number, ' ', Version) FROM dbo.ScoringVersions;
            """);
        return lines.Order(StringComparer.Ordinal).ToArray();
    }

    private static string NewConnectionString()
    {
        var connection = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable("TALENT_TEST_SQL") ??
            @"Server=(localdb)\MSSQLLocalDB;Integrated Security=True;TrustServerCertificate=True")
        {
            InitialCatalog = "TalentPilotTest_" + Guid.NewGuid().ToString("N"),
            Pooling = false
        };
        return connection.ConnectionString;
    }

    private static async Task DropAsync(string connectionString)
    {
        var target = new SqlConnectionStringBuilder(connectionString);
        var master = new SqlConnectionStringBuilder(connectionString) { InitialCatalog = "master" };
        await using var server = new SqlConnection(master.ConnectionString);
        await server.OpenAsync();
        await server.ExecuteAsync($"DROP DATABASE IF EXISTS [{target.InitialCatalog}]");
    }
}
