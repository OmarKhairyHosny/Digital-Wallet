using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wallet.Api;

namespace Wallet.UnitTests.Api;

/// <summary>
/// The Data Protection keys live in the folder its setting names, so what one run of the
/// wallet encrypts a later run, or another copy installed elsewhere, can read (ADR 0010).
/// </summary>
public sealed class DataProtectionKeysTests
{
    private const string KeysPathSetting = "WALLET_DATA_PROTECTION_KEYS_PATH";
    private const string Purpose = "DataProtectionKeysTests";
    private const string Secret = "an authenticator secret";

    [Fact]
    public void The_keys_setting_is_the_documented_environment_variable()
    {
        Assert.Equal(KeysPathSetting, DataProtectionKeys.KeysPathSetting);
        Assert.Equal("digital-wallet", DataProtectionKeys.ApplicationName);
    }

    [Fact]
    public async Task A_second_host_with_the_same_folder_and_another_content_root_reads_what_the_first_encrypted()
    {
        using var keys = new TempFolder();
        using var firstRoot = new TempFolder();
        using var secondRoot = new TempFolder();

        string encrypted;
        await using (var first = Build(keys.Path, firstRoot.Path))
        {
            encrypted = Protector(first).Protect(Secret);
        }

        Assert.NotEmpty(Directory.GetFiles(keys.Path, "*.xml"));

        await using var second = Build(keys.Path, secondRoot.Path);
        Assert.Equal(Secret, Protector(second).Unprotect(encrypted));
    }

    [Fact]
    public async Task A_host_with_another_folder_cannot_read_it()
    {
        using var keys = new TempFolder();
        using var otherKeys = new TempFolder();
        using var root = new TempFolder();

        await using var first = Build(keys.Path, root.Path);
        var encrypted = Protector(first).Protect(Secret);

        await using var other = Build(otherKeys.Path, root.Path);
        Assert.ThrowsAny<CryptographicException>(() => Protector(other).Unprotect(encrypted));
    }

    [Fact]
    public async Task The_wallet_creates_the_keys_folder_when_it_does_not_exist()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var parent = new TempFolder();
        var keys = Path.Combine(parent.Path, "nested", "keys");
        var builder = TestWallet.CreateBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [KeysPathSetting] = keys,
        });
        await using var app = WalletApi.Build(builder);

        await app.StartAsync(cancellationToken);

        Assert.True(Directory.Exists(keys));
        await app.StopAsync(cancellationToken);
    }

    [Fact]
    public async Task The_wallet_does_not_start_without_its_keys_setting()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var builder = TestWallet.CreateBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [KeysPathSetting] = "",
        });
        await using var app = WalletApi.Build(builder);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => app.StartAsync(cancellationToken));

        Assert.Contains(KeysPathSetting, error.Message, StringComparison.Ordinal);
    }

    private static WebApplication Build(string keysPath, string contentRoot)
    {
        Directory.CreateDirectory(contentRoot);
        var builder = WalletApi.CreateBuilder([$"--{WalletApi.PortSetting}=5098", $"--contentRoot={contentRoot}"]);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [KeysPathSetting] = keysPath,
        });
        return WalletApi.Build(builder);
    }

    private static IDataProtector Protector(WebApplication app) =>
        app.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector(Purpose);
}
