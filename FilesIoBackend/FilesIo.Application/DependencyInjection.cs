using FilesIo.Application.Files;
using FilesIo.Application.Options;
using FilesIo.Application.Uploads;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace FilesIo.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddFilesIoApplication(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<UploadOptions>()
            .Bind(configuration.GetSection(UploadOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<UploadOptions>, UploadOptionsValidator>();

        services.AddOptions<ShareOptions>()
            .Bind(configuration.GetSection(ShareOptions.SectionName))
            .ValidateDataAnnotations()
            .Validate(o => o.PublicBaseUrl.EndsWith('/') || o.PublicBaseUrl.EndsWith('=') || o.PublicBaseUrl.EndsWith('#'),
                "Shares:PublicBaseUrl must end with '/', '=' or '#' so the token can be appended.")
            .ValidateOnStart();

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<UploadService>();
        services.AddSingleton<FileShareService>();
        services.AddSingleton<ExpiredDataCleanup>();
        return services;
    }
}
