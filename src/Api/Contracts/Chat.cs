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

/// <summary>
/// A piece of the streamed answer (Markdown); the answer is the concatenation of all pieces. The first event
/// (<c>sources</c>) has no text and lists the pages and products the answer may name, so a client can link the ones the
/// model mentions without a link.
/// </summary>
public sealed record ChatDelta(
    string Text,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ChatSourceLink[]? Sources = null);

/// <summary>A page or product the answer may name, and its site path.</summary>
public sealed record ChatSourceLink(string Title, string Path);
