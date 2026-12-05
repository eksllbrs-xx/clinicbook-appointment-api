namespace ClinicBook.Api.Infrastructure.Notifications;

public static class NotificationServiceCollectionExtensions
{
    public static IServiceCollection AddClinicNotifications(this IServiceCollection services)
    {
        services.AddOptions<NotificationOptions>()
            .BindConfiguration(NotificationOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddScoped<BookingEmailComposer>();
        services.AddSingleton<INotificationSender, LoggingNotificationSender>();

        // One instance, both injectable (tests call ProcessBatchAsync) and run as a hosted service.
        services.AddSingleton<OutboxProcessor>();
        services.AddHostedService(sp => sp.GetRequiredService<OutboxProcessor>());
        return services;
    }
}
