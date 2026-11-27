using System.Text.Json;
using Nop.Plugin.Misc.Headless.Models;

namespace Nop.Plugin.Misc.Headless.Services;

/// <summary>
/// Product data nopCommerce has no field for, kept as one JSON generic attribute per product
/// (<see cref="HeadlessDefaults.DetailsAttribute"/>). Products created in the admin have none: no specs, zero stats.
/// </summary>
public record ProductDetails(
    IReadOnlyList<ProductSpec>? Specs,
    double Rating,
    int ReviewCount,
    int UnitsSold,
    double ReturnRate,
    int? WeightGrams,
    int? WarrantyMonths,
    DateOnly? ReleaseDate)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static readonly ProductDetails Empty = new([], 0, 0, 0, 0, null, null, null);

    public static ProductDetails Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Empty;
        }

        try
        {
            return JsonSerializer.Deserialize<ProductDetails>(json, JsonOptions) ?? Empty;
        }
        catch (JsonException)
        {
            return Empty;
        }
    }

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);
}
