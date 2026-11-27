namespace Nop.Plugin.Misc.Headless.Models;

// The JSON of the /headless endpoints (camelCase, see Controllers/HeadlessController), as the API's adapter parses it
// (src/Api/Commerce). Amounts are invariant decimal strings with two places.

public record Money(string Amount, string Currency);

public record ProductImage(string Url, int? Width, int? Height, string Alt);

public record ProductSpec(string Label, string Value, string? Unit);

public record ProductStats(double Rating, int ReviewCount, int UnitsSold, double ReturnRate);

public record ProductJson(
    string Sku,
    string Slug,
    string Title,
    string Description,
    string? Category,
    string? Brand,
    ProductImage? Image,
    Money? Price,
    int Stock,
    IReadOnlyList<ProductSpec> Specs,
    ProductStats Stats,
    int? WeightGrams,
    int? WarrantyMonths,
    DateOnly? ReleaseDate,
    DateTimeOffset UpdatedAt);

public record Page<T>(int Total, int Offset, IReadOnlyList<T> Items);

public record CartItemJson(
    string Id, string? Sku, string? Slug, string Title, ProductImage? Image, Money UnitPrice, int Quantity, Money Total, int Stock);

public record CartJson(string Id, IReadOnlyList<CartItemJson> Items, int ItemCount, Money Subtotal, Money Total);
