using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.Extensions.Options;

namespace Wallet.Api;

/// <summary>
/// Keeps the Data Protection keys in the folder named by <see cref="KeysPathSetting"/>, so
/// what one run encrypts (authenticator secrets) a later run, or another copy of the wallet
/// using the same folder, can still read (ADR 0010).
/// </summary>
public static class DataProtectionKeys
{
    /// <summary>
    /// The environment variable that names the keys folder. A relative path counts from the
    /// directory the wallet is started in. The wallet does not start without it;
    /// <c>.env.example</c> lists it with its value.
    /// </summary>
    public const string KeysPathSetting = "WALLET_DATA_PROTECTION_KEYS_PATH";

    /// <summary>
    /// Fixed, so the keys do not depend on where the wallet is installed.
    /// </summary>
    public const string ApplicationName = "digital-wallet";

    internal static void AddDataProtectionKeys(IServiceCollection services)
    {
        // Runs before the other start-up checks, so a missing setting is named first.
        services.AddHostedService<DataProtectionKeysCheck>();

        services.AddDataProtection().SetApplicationName(ApplicationName);
        services.AddSingleton<IConfigureOptions<KeyManagementOptions>>(provider =>
            new ConfigureOptions<KeyManagementOptions>(options =>
                options.XmlRepository = new FileSystemXmlRepository(
                    KeysFolder(provider.GetRequiredService<IConfiguration>()),
                    provider.GetRequiredService<ILoggerFactory>())));
    }

    /// <summary>The keys folder the setting names, created when it does not exist.</summary>
    internal static DirectoryInfo KeysFolder(IConfiguration configuration)
    {
        var value = configuration[KeysPathSetting];
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException(
                $"Set {KeysPathSetting} to the folder that keeps the Data Protection keys; " +
                ".env.example shows the value.");
        }

        // Path.GetFullPath counts a relative path from the directory the wallet is started in.
        return Directory.CreateDirectory(Path.GetFullPath(value));
    }
}

/// <summary>Stops the wallet from starting without a keys folder (ADR 0010).</summary>
internal sealed class DataProtectionKeysCheck(IConfiguration configuration) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        DataProtectionKeys.KeysFolder(configuration);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
