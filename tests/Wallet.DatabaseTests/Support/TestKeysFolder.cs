using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Wallet.Api;

namespace Wallet.DatabaseTests.Support;

/// <summary>
/// Gives a wallet built for a test its Data Protection keys setting (ADR 0010): a temporary
/// folder of its own, removed when the app is disposed. It does not rely on the environment.
/// </summary>
internal static class TestKeysFolder
{
    public static void GiveTo(WebApplicationBuilder builder)
    {
        var path = TempFolder.NewPath();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [DataProtectionKeys.KeysPathSetting] = path,
        });
        // Created by the container when the app starts, so disposing the app removes it.
        builder.Services.AddSingleton<IHostedService>(_ => new RemovesFolder(path));
    }

    private sealed class RemovesFolder(string path) : IHostedService, IDisposable
    {
        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public void Dispose() => TempFolder.Remove(path);
    }
}

/// <summary>A temporary folder path of a test's own, removed when disposed.</summary>
internal sealed class TempFolder : IDisposable
{
    public TempFolder() => Directory.CreateDirectory(Path);

    public string Path { get; } = NewPath();

    public static string NewPath() =>
        System.IO.Path.Combine(System.IO.Path.GetTempPath(), "wallet-tests-" + Guid.NewGuid().ToString("N"));

    public static void Remove(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }

    public void Dispose() => Remove(Path);
}
