using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using TalentPipeline.Notifications;

namespace TalentPipeline.Api.Tests;

public class PilotApplication : WebApplicationFactory<Program>
{
    private readonly string? sharedConnectionString;
    private readonly Dictionary<string, string?> settings;

    public PilotApplication()
        : this(null, [])
    {
    }

    // A host built with another host's connection string reuses that database and leaves dropping it to its owner.
    internal PilotApplication(string? sharedConnectionString, Dictionary<string, string?> settings)
    {
        this.sharedConnectionString = sharedConnectionString;
        this.settings = settings;
    }

    internal string AdminHandoffPath { get; } =
        Path.Combine(Path.GetTempPath(), "talent-pilot-tests", Guid.NewGuid().ToString("N"), "pilot-admin.txt");

    internal TestMailbox Mailbox { get; } = new();

    // Hosts derived with WithWebHostBuilder run this method again, so the database name is fixed per instance to
    // keep them on the database this instance drops.
    private readonly string ownConnectionString = CreateConnectionString();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        var configuration = new Dictionary<string, string?>(settings)
        {
            ["ConnectionStrings:Pilot"] = sharedConnectionString ?? ownConnectionString,
            ["Pilot:AdminHandoff:Path"] = AdminHandoffPath
        };
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(configuration));
        builder.UseEnvironment("Testing");
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IPilotMailSender>(Mailbox);
            ConfigureServices(services);
        });
    }

    protected virtual void ConfigureServices(IServiceCollection services)
    {
    }

    internal string? ConnectionString => sharedConnectionString is null ? ownConnectionString : null;

    private static string CreateConnectionString()
    {
        var connection = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable("TALENT_TEST_SQL") ??
            @"Server=(localdb)\MSSQLLocalDB;Integrated Security=True;TrustServerCertificate=True");
        connection.InitialCatalog = "TalentPilotTest_" + Guid.NewGuid().ToString("N");
        connection.Pooling = false;
        connection.ConnectTimeout = Math.Min(connection.ConnectTimeout, 5);
        return connection.ConnectionString;
    }

    public HttpClient CreateSession() => CreateClient(new WebApplicationFactoryClientOptions
    {
        AllowAutoRedirect = false,
        BaseAddress = new Uri("https://localhost")
    });

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        var handoffDirectory = Path.GetDirectoryName(AdminHandoffPath)!;
        if (Directory.Exists(handoffDirectory))
            Directory.Delete(handoffDirectory, recursive: true);
        if (ConnectionString is null)
            return;

        var target = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(ConnectionString);
        var database = target.InitialCatalog;
        target.InitialCatalog = "master";
        await using var connection = new Microsoft.Data.SqlClient.SqlConnection(target.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"DROP DATABASE IF EXISTS [{database}]";
        await command.ExecuteNonQueryAsync();
    }
}
