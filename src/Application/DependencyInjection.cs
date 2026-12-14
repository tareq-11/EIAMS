using System.Globalization;
using Application.Abstractions.Behaviors;
using Application.Abstractions.Messaging;
using Application.Abstractions.Posting;
using Application.Abstractions.WarehouseDocuments;
using Application.WarehouseDocuments;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using SharedKernel;

namespace Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(
        this IServiceCollection services,
        Action<PerformanceMonitoringOptions>? configurePerformance = null)
    {
        services.AddOptions<PerformanceMonitoringOptions>()
            .Configure(options => configurePerformance?.Invoke(options))
            .Validate(options => options.SlowHandlerThresholdMilliseconds > 0,
                "PerformanceMonitoring:SlowHandlerThresholdMilliseconds must be greater than zero.")
            .ValidateOnStart();

        services.Scan(scan => scan.FromAssembliesOf(typeof(DependencyInjection))
            .AddClasses(classes => classes.AssignableTo(typeof(IQueryHandler<,>)), publicOnly: false)
                .AsImplementedInterfaces()
                .WithScopedLifetime()
            .AddClasses(classes => classes.AssignableTo(typeof(ICommandHandler<>)), publicOnly: false)
                .AsImplementedInterfaces()
                .WithScopedLifetime()
            .AddClasses(classes => classes.AssignableTo(typeof(ICommandHandler<,>)), publicOnly: false)
                .AsImplementedInterfaces()
                .WithScopedLifetime());

        // Order matters: registration is inner-to-outer, producing the runtime chain
        // Logging → Performance → Validation → Audit → handler.
        services.Decorate(typeof(ICommandHandler<,>), typeof(AuditCommandDecorator.CommandHandler<,>));
        services.Decorate(typeof(ICommandHandler<>), typeof(AuditCommandDecorator.CommandBaseHandler<>));

        services.Decorate(typeof(ICommandHandler<,>), typeof(ValidationDecorator.CommandHandler<,>));
        services.Decorate(typeof(ICommandHandler<>), typeof(ValidationDecorator.CommandBaseHandler<>));
        services.Decorate(typeof(IQueryHandler<,>), typeof(ValidationDecorator.QueryHandler<,>));

        services.Decorate(typeof(IQueryHandler<,>), typeof(PerformanceDecorator.QueryHandler<,>));
        services.Decorate(typeof(ICommandHandler<,>), typeof(PerformanceDecorator.CommandHandler<,>));
        services.Decorate(typeof(ICommandHandler<>), typeof(PerformanceDecorator.CommandBaseHandler<>));

        services.Decorate(typeof(IQueryHandler<,>), typeof(LoggingDecorator.QueryHandler<,>));
        services.Decorate(typeof(ICommandHandler<,>), typeof(LoggingDecorator.CommandHandler<,>));
        services.Decorate(typeof(ICommandHandler<>), typeof(LoggingDecorator.CommandBaseHandler<>));

        services.Scan(scan => scan.FromAssembliesOf(typeof(DependencyInjection))
            .AddClasses(classes => classes.AssignableTo(typeof(IDomainEventHandler<>)), publicOnly: false)
            .AsImplementedInterfaces()
            .WithScopedLifetime());

        // Framework-default messages (rules without WithMessage) must reach API consumers in
        // Arabic like the explicit messages; WithMessage overrides remain unaffected.
        ValidatorOptions.Global.LanguageManager.Culture = new CultureInfo("ar");

        services.AddValidatorsFromAssembly(typeof(DependencyInjection).Assembly, includeInternalTypes: true);

        services.AddScoped<IWarehouseDocumentDraftFactory, WarehouseDocumentDraftFactory>();

        services.Scan(scan => scan.FromAssembliesOf(typeof(DependencyInjection))
            .AddClasses(classes => classes.AssignableTo<IDocumentSubmissionValidator>(), publicOnly: false)
            .AsImplementedInterfaces()
            .WithScopedLifetime());

        return services;
    }
}
