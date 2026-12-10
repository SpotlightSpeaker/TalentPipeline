using Microsoft.Data.SqlClient;

namespace TalentPipeline.Infrastructure;

public sealed class SqlConnectionFactory(IConfiguration configuration)
{
    public string ConnectionString { get; } = configuration.GetConnectionString("Pilot")
        ?? throw new InvalidOperationException("Configure ConnectionStrings:Pilot for the dedicated pilot database.");

    public async Task<SqlConnection> OpenAsync(CancellationToken cancellationToken = default)
    {
        var connection = new SqlConnection(ConnectionString);
        try
        {
            await connection.OpenAsync(cancellationToken);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }
}
