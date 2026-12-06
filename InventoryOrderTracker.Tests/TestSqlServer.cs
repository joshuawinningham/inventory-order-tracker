using System.Net.Sockets;
using Microsoft.Data.SqlClient;
using Testcontainers.MsSql;

namespace InventoryOrderTracker.Tests;

/// <summary>
/// Finds a SQL Server engine for the test run, without ever touching Azure:
/// 1. the server named by ORDERTRACKER_TEST_SQL (used in CI), otherwise
/// 2. the local development container, if scripts/dev-services.sh has it running, otherwise
/// 3. a throwaway container started for this run and removed when it ends.
/// Each test class then gets its own database on that server.
/// </summary>
public static class TestSqlServer
{
    public const string Image = "mcr.microsoft.com/mssql/azure-sql-db-server:latest";

    private static readonly Lazy<Task<string>> Server = new(FindOrStartAsync);

    /// <summary>A connection string for the server, with no database selected.</summary>
    public static Task<string> GetConnectionStringAsync() => Server.Value;

    private static readonly SemaphoreSlim CreateLock = new(1, 1);

    /// <summary>
    /// Creates an empty database and returns its connection string. Creation is done one
    /// at a time and retried: a container that has only just started accepting
    /// connections can still fail CREATE DATABASE for a few seconds.
    /// </summary>
    public static async Task<string> CreateDatabaseAsync(string name)
    {
        var server = await GetConnectionStringAsync();
        var master = new SqlConnectionStringBuilder(server) { InitialCatalog = "master" }.ConnectionString;

        await CreateLock.WaitAsync();
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    await using var connection = new SqlConnection(master);
                    await connection.OpenAsync();
                    await using var command = connection.CreateCommand();
                    command.CommandText =
                        $"IF NOT EXISTS (SELECT 1 FROM sys.databases WHERE name = N'{name}') CREATE DATABASE [{name}];";
                    await command.ExecuteNonQueryAsync();

                    command.CommandText = $"SELECT state_desc FROM sys.databases WHERE name = N'{name}';";
                    if ((string?)await command.ExecuteScalarAsync() == "ONLINE")
                        break;
                    throw new InvalidOperationException($"Database {name} is not online yet.");
                }
                catch (Exception e) when (attempt < 10 && e is SqlException or InvalidOperationException)
                {
                    await Task.Delay(TimeSpan.FromSeconds(2));
                }
            }
        }
        finally
        {
            CreateLock.Release();
        }

        return new SqlConnectionStringBuilder(server) { InitialCatalog = name }.ConnectionString;
    }

    private static async Task<string> FindOrStartAsync()
    {
        var fromEnvironment = Environment.GetEnvironmentVariable("ORDERTRACKER_TEST_SQL");
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
            return fromEnvironment;

        var devPassword = ReadDevServicesPassword();
        if (devPassword is not null && await IsListeningAsync("127.0.0.1", 1433))
            return $"Server=localhost,1433;User Id=sa;Password={devPassword};TrustServerCertificate=true";

        var container = new MsSqlBuilder().WithImage(Image).Build();
        await container.StartAsync();
        return container.GetConnectionString();
    }

    private static string? ReadDevServicesPassword()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var file = Path.Combine(dir.FullName, ".dev-services.env");
            if (!File.Exists(file))
                continue;

            return File.ReadLines(file)
                .Where(line => line.StartsWith("MSSQL_SA_PASSWORD="))
                .Select(line => line["MSSQL_SA_PASSWORD=".Length..].Trim())
                .FirstOrDefault();
        }
        return null;
    }

    private static async Task<bool> IsListeningAsync(string host, int port)
    {
        try
        {
            using var client = new TcpClient();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            await client.ConnectAsync(host, port, timeout.Token);
            return true;
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException)
        {
            return false;
        }
    }
}
