namespace Nop.Plugin.Misc.Headless;

public static class HeadlessDefaults
{
    /// <summary>The plugin's system name (plugin.json); also the payment method and the provider of customer records.</summary>
    public const string SystemName = "Misc.Headless";

    /// <summary>Product generic attribute: the plugin-owned product data as JSON (<see cref="Services.ProductDetails"/>).</summary>
    public const string DetailsAttribute = "Headless.Details";

    /// <summary>Picture generic attribute: "{width}x{height}" of the original image, where known.</summary>
    public const string SizeAttribute = "Headless.Size";

    /// <summary>Cart (guest customer) generic attribute: hex SHA-256 of the cart token.</summary>
    public const string CartTokenAttribute = "Headless.CartTokenSha256";

    /// <summary>Cart (guest customer) generic attribute: set once the cart has been checked out.</summary>
    public const string CartClosedAttribute = "Headless.CartClosed";

    /// <summary>Order custom value: the fake card's payment reference, passed from checkout to the payment method.</summary>
    public const string PaymentReferenceValue = "Payment reference";
}
