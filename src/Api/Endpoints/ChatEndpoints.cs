using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using Api.Chat;
using Api.Contracts;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace Api.Endpoints;

public static class ChatEndpoints
{
    /// <summary>Event type of the last event when the answer broke off (the model is down or still downloading).</summary>
    public const string ErrorEvent = "error";
    public const string SourcesEvent = "sources";

    /// <summary>
    /// Maps the site assistant. Always mapped, so the contract is documented; without a configured chat model
    /// (<see cref="ChatServiceCollectionExtensions.AddChat"/>) it answers 503.
    /// </summary>
    public static IEndpointRouteBuilder MapChatEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/chat", Chat)
            .WithTags("Chat")
            .WithName("Chat")
            .WithSummary("Ask the site assistant")
            .WithDescription($"Answers the last (`user`) message of the conversation with the local chat model, from the site's " +
                $"pages and products matching it (content search and product index); answers link them by site path. At most " +
                $"{ChatAssistant.MaxMessages} messages of up to {ChatAssistant.MaxMessageLength} characters each. Streams " +
                $"`text/event-stream`: a first `{SourcesEvent}` event lists the pages and products the answer may name (`sources`: " +
                $"title and path, for linking mentions the model left unlinked), `message` events carry pieces of the Markdown " +
                $"answer, and an `{ErrorEvent}` event (with a " +
                $"message for the visitor) ends an answer that broke off. 503 when no chat model is configured, 429 when too " +
                $"many answers are being generated. Never cached.")
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .RequireRateLimiting(ChatServiceCollectionExtensions.RateLimitPolicy)
            .AddEndpointFilter(async (context, next) =>
            {
                context.HttpContext.Response.Headers.CacheControl = "no-store";
                return await next(context);
            });

        return app;
    }

    private static Results<ServerSentEventsResult<ChatDelta>, BadRequest<ProblemDetails>, ProblemHttpResult> Chat(
        ChatRequest request, IServiceProvider services, ILogger<ChatAssistant> logger, CancellationToken ct)
    {
        if (services.GetService<ChatAssistant>() is not { } assistant)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Service unavailable",
                detail: "The chat is not enabled.");
        }

        if (ChatAssistant.Validate(request) is { } error)
        {
            return TypedResults.BadRequest(Problems.BadRequest(error));
        }

        return TypedResults.ServerSentEvents(Events(assistant, request, logger, ct));
    }

    /// <summary>
    /// The sources, then the answer as events. The status is already sent when the model fails, so a failure ends the
    /// stream with an error event instead; its details stay in the log.
    /// </summary>
    private static async IAsyncEnumerable<SseItem<ChatDelta>> Events(
        ChatAssistant assistant, ChatRequest request, ILogger logger, [EnumeratorCancellation] CancellationToken ct)
    {
        var sources = await assistant.RetrieveAsync(await assistant.SearchQuestionAsync(request.Messages, ct), request.Messages, ct);
        yield return new SseItem<ChatDelta>(new ChatDelta("", ChatAssistant.Links(sources)), SourcesEvent);
        await using var pieces = assistant.AnswerAsync(request, sources, ct).GetAsyncEnumerator(ct);
        while (true)
        {
            bool more, failed = false;
            try
            {
                more = await pieces.MoveNextAsync();
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogError(ex, "The chat model failed to answer");
                more = false;
                failed = true;
            }

            if (failed)
            {
                yield return new SseItem<ChatDelta>(
                    new ChatDelta("Sorry, the assistant is not available right now. Please try again later."), ErrorEvent);
            }

            if (!more)
            {
                yield break;
            }

            yield return new SseItem<ChatDelta>(new ChatDelta(pieces.Current));
        }
    }
}
