using MaxContact.Core.Services;
using Microsoft.Extensions.DependencyInjection;

namespace MaxContact.Core;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddMaxContact(
        this IServiceCollection services, Action<MaxContactOptions>? configure = null)
    {
        var options = new MaxContactOptions();
        configure?.Invoke(options);

        services.AddSingleton(options);
        services.AddSingleton<BrowserService>();
        services.AddSingleton<SessionStorageService>();
        services.AddSingleton<MaxAuthService>();

        return services;
    }
}
