using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SendToServer.Ssh;

namespace SendToServer.Tests;

public sealed class ViewerFactory : WebApplicationFactory<Program>
{
    private readonly Dictionary<string, string?> _settings;

    public ViewerFactory(Dictionary<string, string?>? settings = null)
    {
        _settings = settings ?? new Dictionary<string, string?>();
        _settings.TryAdd("Ssh:RootPath", "/srv");
    }

    public FakeRemoteFileService Remote { get; } = new();

    public FakeRemoteUploadService Upload { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            configuration.AddInMemoryCollection(_settings);
        });
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IRemoteFileService>();
            services.AddSingleton<IRemoteFileService>(Remote);
            services.RemoveAll<IRemoteUploadService>();
            services.AddSingleton<IRemoteUploadService>(Upload);
        });
    }
}
