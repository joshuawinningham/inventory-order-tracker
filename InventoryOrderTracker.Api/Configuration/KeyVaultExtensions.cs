using Azure.Identity;

namespace InventoryOrderTracker.Api.Configuration;

public static class KeyVaultExtensions
{
    /// <summary>
    /// When KeyVault:Uri is set, loads every secret in that vault into configuration at
    /// startup, signing in with the app's managed identity (or your `az login` locally).
    /// A secret named "Entra--ClientId" becomes the setting "Entra:ClientId", and vault
    /// values win over appsettings files and environment variables.
    ///
    /// Local development and the tests leave KeyVault:Uri unset and never contact Azure.
    /// </summary>
    public static void AddOrderTrackerKeyVault(this WebApplicationBuilder builder)
    {
        var vaultUri = builder.Configuration["KeyVault:Uri"];
        if (string.IsNullOrWhiteSpace(vaultUri))
            return;

        builder.Configuration.AddAzureKeyVault(new Uri(vaultUri), new DefaultAzureCredential());
    }
}
