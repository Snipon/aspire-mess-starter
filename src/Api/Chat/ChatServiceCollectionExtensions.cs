using System.Threading.RateLimiting;
using Api.Status;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Api.Chat;

public static class ChatServiceCollectionExtensions
{
    /// <summary>Connection string name of the chat model (the AppHost's Ollama model resource).</summary>
    public const string ConnectionName = "chat";

    /// <summary>Rate limiting policy of the chat endpoint.</summary>
    public const string RateLimitPolicy = "chat";

    /// <summary>
    /// Registers the <see cref="ChatAssistant"/> on an Ollama chat model when <c>ConnectionStrings:chat</c> is set
    /// (<c>Endpoint=...;Model=...</c>). Without it (e.g. on Azure) the chat is off: no services, and the endpoint answers
    /// 503. The rate limiting policy is always registered, because the endpoint is always mapped.
    /// </summary>
    public static IHostApplicationBuilder AddChat(this IHostApplicationBuilder builder)
    {
        // The model runs on the CPU and is the scarce resource, so the limit is on concurrent answers. It is not per
        // visitor: the API sees only the web server, which limits each visitor itself (src/pages/api/chat.ts).
        builder.Services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.AddConcurrencyLimiter(RateLimitPolicy, limiter =>
            {
                limiter.PermitLimit = builder.Configuration.GetValue("Chat:MaxConcurrentAnswers", 2);
                limiter.QueueLimit = builder.Configuration.GetValue("Chat:MaxQueuedAnswers", 4);
                limiter.QueueProcessingOrder = QueueProcessingOrder.OldestFirst;
            });
        });

        if (string.IsNullOrEmpty(builder.Configuration.GetConnectionString(ConnectionName)))
        {
            return builder;
        }

        builder.AddOllamaApiClient(ConnectionName, s => s.DisableHealthChecks = true).AddChatClient();

        // An answer streams for up to a minute or two on a CPU: no standard resilience (its 10 s attempt timeout would
        // cut answers off, and its retries would generate them again). The integration names its client like this.
#pragma warning disable EXTEXP0001 // RemoveAllResilienceHandlers is marked experimental
        builder.Services.AddHttpClient($"{ConnectionName}_httpClient", http => http.Timeout = TimeSpan.FromMinutes(3))
            .RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001

        // Degraded, not Unhealthy: the status page shows it, /health stays 200 and the rest of the site is unaffected.
        builder.Services.AddHealthChecks()
            .AddCheck<ChatHealthCheck>(ConnectionName, HealthStatus.Degraded, [StatusReporter.DependencyTag], StatusReporter.CheckTimeout);
        builder.Services.AddScoped<ChatAssistant>(); // scoped: the commerce source is a typed HttpClient
        return builder;
    }
}
