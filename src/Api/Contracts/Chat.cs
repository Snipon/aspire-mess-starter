using System.Text.Json.Serialization;

namespace Api.Contracts;

/// <summary>A conversation with the site assistant, oldest message first; the last one is the visitor's question.</summary>
public sealed record ChatRequest(ChatTurn[] Messages);

/// <summary>One message of the conversation. Assistant messages are the assistant's earlier answers, sent back as context.</summary>
public sealed record ChatTurn(ChatTurnRole Role, string Content);

[JsonConverter(typeof(JsonStringEnumConverter<ChatTurnRole>))]
public enum ChatTurnRole
{
    [JsonStringEnumMemberName("user")] User,
    [JsonStringEnumMemberName("assistant")] Assistant,
}

/// <summary>A piece of the streamed answer (Markdown); the answer is the concatenation of all pieces.</summary>
public sealed record ChatDelta(string Text);
