namespace Api.Commerce.NopCommerce;

// The JSON of the Misc.Headless plugin's endpoints (src/Commerce/Nop.Plugin.Misc.Headless).

internal sealed record NopProductPage(int Total, int Offset, NopProduct[] Items);

internal sealed record NopProduct(
    string Sku,
    string Slug,
    string Title,
    string? Description,
    string? Category,
    string? Brand,
    NopImage? Image,
    NopMoney? Price,
    int Stock,
    NopSpec[]? Specs,
    NopStats? Stats,
    int? WeightGrams,
    int? WarrantyMonths,
    DateOnly? ReleaseDate,
    DateTimeOffset UpdatedAt);

internal sealed record NopImage(string Url, int? Width, int? Height, string? Alt);

/// <summary>Prices are invariant decimal strings with two places (<c>"1487.99"</c>); more places parse too.</summary>
internal sealed record NopMoney(string Amount, string Currency);

internal sealed record NopSpec(string Label, string Value, string? Unit);

internal sealed record NopStats(double Rating, int ReviewCount, int UnitsSold, double ReturnRate);

internal sealed record NopCart(string Id, string? Token, NopCartItem[] Items, int ItemCount, NopMoney? Subtotal, NopMoney? Total);

internal sealed record NopCartItem(
    string Id, string? Sku, string? Slug, string Title, NopImage? Image, NopMoney? UnitPrice, int Quantity, NopMoney? Total, int Stock);

internal sealed record NopReceipt(
    string OrderNumber,
    DateTimeOffset PlacedAt,
    string Email,
    string PaymentReference,
    string CardLast4,
    NopCartItem[] Items,
    int ItemCount,
    NopMoney? Total);

internal sealed record NopOrderPage(int Total, int Offset, NopOrder[] Items);

internal sealed record NopOrder(
    string OrderNumber,
    DateTimeOffset PlacedAt,
    string State,
    string Email,
    NopCartItem[] Items,
    int ItemCount,
    NopMoney? Total);

internal sealed record NopError(string Error, string Message, Dictionary<string, string>? Fields, int? Available);
