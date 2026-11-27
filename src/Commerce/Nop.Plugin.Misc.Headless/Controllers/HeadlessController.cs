using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;

namespace Nop.Plugin.Misc.Headless.Controllers;

/// <summary>
/// Shared plumbing of the JSON endpoints: the X-Api-Key check (COMMERCE_API_KEY, compared in constant time), JSON
/// bodies, and camelCase JSON responses (System.Text.Json, not nopCommerce's PascalCase MVC settings) that no cache may
/// keep (carts and stock change per request). A plain <see cref="ControllerBase"/>: none of nopCommerce's storefront
/// filters (last activity, visited page, ...) and no antiforgery.
/// </summary>
public abstract class HeadlessController : ControllerBase
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static readonly byte[] ApiKey = Encoding.UTF8.GetBytes(Environment.GetEnvironmentVariable("COMMERCE_API_KEY") ?? string.Empty);

    /// <summary>The 401 response unless the request carries the API key; an empty key refuses every request.</summary>
    protected IActionResult? Denied()
    {
        var actual = Encoding.UTF8.GetBytes(Request.Headers["X-Api-Key"].ToString());
        return ApiKey.Length > 0 && CryptographicOperations.FixedTimeEquals(ApiKey, actual)
            ? null
            : Error(401, "unauthorized", "Missing or invalid X-Api-Key header.");
    }

    protected IActionResult Json(object? data, int status = 200)
    {
        Response.Headers.CacheControl = "no-store";
        return new ContentResult
        {
            Content = JsonSerializer.Serialize(data, JsonOptions),
            ContentType = "application/json; charset=utf-8",
            StatusCode = status,
        };
    }

    protected IActionResult Error(int status, string code, string message, IDictionary<string, object?>? extra = null)
    {
        var body = new Dictionary<string, object?> { ["error"] = code, ["message"] = message };
        foreach (var (key, value) in extra ?? new Dictionary<string, object?>())
        {
            body[key] = value;
        }

        return Json(body, status);
    }

    /// <summary>One JSON object of <paramref name="head"/>'s properties followed by <paramref name="rest"/>'s.</summary>
    protected static JsonObject Merge(object head, object rest)
    {
        var merged = JsonSerializer.SerializeToNode(head, JsonOptions)!.AsObject();
        foreach (var (key, value) in JsonSerializer.SerializeToNode(rest, JsonOptions)!.AsObject().ToList())
        {
            merged[key] = value?.DeepClone();
        }

        return merged;
    }

    /// <summary>The request's JSON body; an empty object when it is missing or not JSON.</summary>
    protected async Task<JsonElement> BodyAsync()
    {
        try
        {
            using var document = await JsonDocument.ParseAsync(Request.Body);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return default;
        }
    }

    protected int QueryInt(string name, int fallback) =>
        Request.Query.TryGetValue(name, out var value) ? int.TryParse(value.ToString(), out var number) ? number : 0 : fallback;
}

/// <summary>Loose reads of JSON bodies, like the casts of a PHP endpoint: missing or mistyped values become defaults.</summary>
internal static class JsonBody
{
    public static JsonElement Get(this JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;

    public static bool IsPresent(this JsonElement element) => element.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null);

    public static string Text(this JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => element.GetString() ?? string.Empty,
        JsonValueKind.Number => element.GetRawText(),
        _ => string.Empty,
    };

    /// <summary>The integer value, <paramref name="fallback"/> when missing, 0 when it is not a number.</summary>
    public static int Int(this JsonElement element, int fallback) => element.ValueKind switch
    {
        JsonValueKind.Undefined or JsonValueKind.Null => fallback,
        JsonValueKind.Number when element.TryGetInt32(out var number) => number,
        JsonValueKind.Number => (int)Math.Clamp(Math.Truncate(element.GetDouble()), int.MinValue, int.MaxValue),
        JsonValueKind.String when int.TryParse(element.GetString()?.Trim(), out var number) => number,
        _ => 0,
    };
}
