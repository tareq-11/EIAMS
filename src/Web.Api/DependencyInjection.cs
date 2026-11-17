using System.Text.Json.Serialization;
using Application.Abstractions.Storage;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Web.Api.Infrastructure;

using Web.Api.Filters;

namespace Web.Api;

public static class DependencyInjection
{
    private const long MultipartOverheadBytes = 64 * 1024;

    public static IServiceCollection AddPresentation(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        long maxFileSize = configuration.GetValue<long?>(
                $"{AttachmentStorageOptions.SectionName}:MaxFileSizeInBytes")
            ?? new AttachmentStorageOptions().MaxFileSizeInBytes;
        long multipartBodyLimit = maxFileSize > long.MaxValue - MultipartOverheadBytes
            ? long.MaxValue
            : maxFileSize + MultipartOverheadBytes;

        services.Configure<FormOptions>(options =>
            options.MultipartBodyLengthLimit = multipartBodyLimit);

        services.Configure<KestrelServerOptions>(options =>
            options.Limits.MaxRequestBodySize = multipartBodyLimit);

        services.AddEndpointsApiExplorer();
        services.AddSwaggerGen();

        services.AddSingleton<RefreshTokenTransport>();

        services
            .AddControllers(options =>
            {
                options.Conventions.Insert(0, new ApiVersionRouteConvention("api/v1"));
                // The count request bodies are closed contracts: an unknown key is a 400 (X3).
                options.Filters.Add<StrictCountRequestBodyFilter>();
                // The sort parameters are closed contracts too: only the exact member name binds.
                options.ModelBinderProviders.Insert(0, new ContractEnumModelBinderProvider());
            })
            .AddJsonOptions(options =>
            {
                options.JsonSerializerOptions.Converters.Add(
                    new JsonStringEnumConverter(allowIntegerValues: false));
            })
            .ConfigureApiBehaviorOptions(options =>
            {
                options.InvalidModelStateResponseFactory = ApiProblemDetails.CreateValidationResponse;
            });

        services.AddExceptionHandler<GlobalExceptionHandler>();
        services.AddProblemDetails();

        return services;
    }
}
