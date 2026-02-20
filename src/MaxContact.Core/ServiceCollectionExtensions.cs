using MaxContact.Core.Services;
using Microsoft.Extensions.DependencyInjection;

namespace MaxContact.Core;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddMaxContact(
        this IServiceCollection services, string? sessionsDir = null, string? imgDir = null)
    {
        services.AddSingleton(sp =>
            new BrowserService(
                sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<BrowserService>>(),
                sessionsDir));

        services.AddSingleton(sp =>
            new SessionStorageService(
                sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<SessionStorageService>>(),
                sessionsDir));

        services.AddSingleton(sp =>
            new MaxAuthService(
                sp.GetRequiredService<BrowserService>(),
                sp.GetRequiredService<SessionStorageService>(),
                sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<MaxAuthService>>(),
                imgDir));

        return services;
    }
}
