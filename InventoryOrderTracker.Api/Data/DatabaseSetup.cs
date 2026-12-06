using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace InventoryOrderTracker.Api.Data;

/// <summary>
/// Schema changes and demo data.
///
/// Locally (Database:MigrateOnStartup = true) this runs every time the API starts.
/// In Azure it never runs inside the web app: the app's managed identity can only read
/// and write rows, so it could not change the schema even if it tried. Instead the deploy
/// script runs this same code once, as the signed-in database admin:
///
///     dotnet run --project InventoryOrderTracker.Api -- --migrate [--grant-app NAME [--app-client-id GUID]]
///
/// That also keeps the web app's startup away from the database, so a paused serverless
/// database cannot make a cold start fail.
/// </summary>
public static partial class DatabaseSetup
{
    public const string MigrateCommand = "--migrate";

    public static void MigrateAndSeed(AppDbContext db)
    {
        db.Database.Migrate();
        DemoOrderSeeder.Seed(db);
    }

    /// <summary>Runs the --migrate command line. Returns the process exit code.</summary>
    public static int RunCommand(string[] args, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            Console.Error.WriteLine("ConnectionStrings:DefaultConnection is not set.");
            return 1;
        }

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(connectionString, sql =>
            {
                sql.EnableRetryOnFailure(maxRetryCount: 8, maxRetryDelay: TimeSpan.FromSeconds(15), errorNumbersToAdd: null);
                sql.CommandTimeout(120);
            })
            .Options;

        using var db = new AppDbContext(options);

        Console.WriteLine("Applying migrations...");
        MigrateAndSeed(db);
        Console.WriteLine($"Schema is current. Orders in the database: {db.Orders.Count()}.");

        var appName = ValueAfter(args, "--grant-app");
        if (appName is not null)
        {
            GrantAppAccess(db, appName, ValueAfter(args, "--app-client-id"));
            Console.WriteLine($"'{appName}' can read and write rows and run the report procedure.");
        }

        return 0;
    }

    /// <summary>
    /// Creates a database user for the web app's managed identity with the least it needs:
    /// read rows, write rows, run the report procedure. No schema changes, no admin.
    /// Safe to run again.
    /// </summary>
    private static void GrantAppAccess(AppDbContext db, string appName, string? appClientId)
    {
        // The name goes into DDL, which cannot take parameters, so it is checked instead.
        if (!IdentityName().IsMatch(appName))
            throw new ArgumentException("The identity name may only contain letters, digits, '-' and '_'.");

#pragma warning disable EF1002 // appName and the SID are validated above; DDL cannot be parameterised.
        var exists = db.Database
            .SqlQuery<int>($"SELECT COUNT(*) AS Value FROM sys.database_principals WHERE name = {appName}")
            .Single() > 0;

        if (!exists)
        {
            try
            {
                // Looks the identity up in Entra ID using the signed-in admin's own access.
                db.Database.ExecuteSqlRaw($"CREATE USER [{appName}] FROM EXTERNAL PROVIDER;");
            }
            catch (SqlException) when (Guid.TryParse(appClientId, out _))
            {
                // Some sign-ins (guest and personal Microsoft accounts) cannot do that lookup.
                // Supplying the identity's client ID directly avoids it.
                var sid = "0x" + Convert.ToHexString(Guid.Parse(appClientId!).ToByteArray());
                db.Database.ExecuteSqlRaw($"CREATE USER [{appName}] WITH SID = {sid}, TYPE = E;");
            }
        }

        db.Database.ExecuteSqlRaw($"""
            ALTER ROLE db_datareader ADD MEMBER [{appName}];
            ALTER ROLE db_datawriter ADD MEMBER [{appName}];
            GRANT EXECUTE ON OBJECT::dbo.usp_ProductDemandReport TO [{appName}];
            """);
#pragma warning restore EF1002
    }

    private static string? ValueAfter(string[] args, string name)
    {
        var index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{1,128}$")]
    private static partial Regex IdentityName();
}
