using Azure.Identity;
using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.Options;

namespace ProductsApi.Messaging;

public static class MessagingServiceCollectionExtensions
{
    public static IServiceCollection AddMessaging(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddOptions<MessagingOptions>()
            .Bind(configuration.GetSection(MessagingOptions.SectionName))
            .ValidateDataAnnotations()
            .Validate(
                options => options.RetryMaxDelaySeconds >= options.RetryBaseDelaySeconds,
                "Messaging:RetryMaxDelaySeconds must be at least RetryBaseDelaySeconds.")
            .ValidateOnStart();

        // Always registered: business code records messages even while publishing is off.
        services.AddScoped<OutboxWriter>();

        var settings = configuration.GetSection(MessagingOptions.SectionName)
            .Get<MessagingOptions>() ?? new MessagingOptions();
        if (!settings.Enabled)
        {
            return services;
        }

        if (string.IsNullOrWhiteSpace(settings.ConnectionString) &&
            string.IsNullOrWhiteSpace(settings.FullyQualifiedNamespace))
        {
            throw new InvalidOperationException(
                "Messaging is enabled but neither Messaging:FullyQualifiedNamespace nor " +
                "Messaging:ConnectionString was configured.");
        }

        // Client and sender are thread-safe and expensive to create: one per app.
        services.AddSingleton(_ =>
        {
            var clientOptions = new ServiceBusClientOptions
            {
                RetryOptions = new ServiceBusRetryOptions
                {
                    Mode = ServiceBusRetryMode.Exponential,
                    MaxRetries = 3,
                    // Keeps a full send (with SDK retries) well inside the claim lease.
                    TryTimeout = TimeSpan.FromSeconds(15)
                }
            };

            return string.IsNullOrWhiteSpace(settings.ConnectionString)
                ? new ServiceBusClient(
                    settings.FullyQualifiedNamespace,
                    new DefaultAzureCredential(),
                    clientOptions)
                : new ServiceBusClient(settings.ConnectionString, clientOptions);
        });
        services.AddSingleton(provider => provider
            .GetRequiredService<ServiceBusClient>()
            .CreateSender(provider.GetRequiredService<IOptions<MessagingOptions>>().Value.QueueName));
        services.AddSingleton<IOutboxTransport, ServiceBusOutboxTransport>();
        services.AddScoped<OutboxProcessor>();
        services.AddHostedService<OutboxDispatcher>();

        return services;
    }
}
