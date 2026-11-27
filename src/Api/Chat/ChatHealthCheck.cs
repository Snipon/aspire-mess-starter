using Microsoft.Extensions.Diagnostics.HealthChecks;
using OllamaSharp;

namespace Api.Chat;

/// <summary>Healthy when Ollama answers and has the chat model; it is still downloading on the first start.</summary>
public sealed class ChatHealthCheck(IOllamaApiClient ollama) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        var model = ollama.SelectedModel;
        var installed = await ollama.ListLocalModelsAsync(ct);
        return installed.Any(m => m.Name == model || m.Name == $"{model}:latest")
            ? HealthCheckResult.Healthy()
            : new HealthCheckResult(context.Registration.FailureStatus, "The chat model is not downloaded yet.");
    }
}
