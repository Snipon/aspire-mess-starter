using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Nop.Web.Framework;
using Nop.Web.Framework.Mvc.Routing;

namespace Nop.Plugin.Misc.Headless.Infrastructure;

/// <summary>
/// Routes of the JSON endpoints for the API (all but /headless/health need the X-Api-Key header; carts also their
/// X-Cart-Token; see Controllers/HeadlessController) and of the admin shortcut. nopCommerce maps only routes from
/// route providers (no attribute routing); the actions' HTTP method attributes pick between routes on the same path.
/// </summary>
public class RouteProvider : IRouteProvider
{
    public void RegisterRoutes(IEndpointRouteBuilder endpointRouteBuilder)
    {
        void Map(string name, string pattern, string controller, string action, string? area = null) =>
            endpointRouteBuilder.MapControllerRoute($"Plugin.Misc.Headless.{name}", pattern,
                area is null ? new { controller, action } : (object)new { controller, action, area });

        Map("Health", "headless/health", "HeadlessProducts", "Health");
        Map("Products", "headless/products", "HeadlessProducts", "List");
        Map("Product", "headless/products/{sku}", "HeadlessProducts", "Get");
        Map("Seed", "headless/seed", "HeadlessProducts", "Seed");
        Map("CartCreate", "headless/carts", "HeadlessCarts", "Create");
        Map("Cart", "headless/carts/{cart}", "HeadlessCarts", "Get");
        Map("CartAdd", "headless/carts/{cart}/items", "HeadlessCarts", "AddItem");
        Map("CartUpdate", "headless/carts/{cart}/items/{item}", "HeadlessCarts", "UpdateItem");
        Map("CartRemove", "headless/carts/{cart}/items/{item}", "HeadlessCarts", "RemoveItem");
        Map("Checkout", "headless/carts/{cart}/checkout", "HeadlessCarts", "Checkout");
        Map("Orders", "headless/orders", "HeadlessCarts", "Orders");

        // Admin UI shortcut (the website's staff bar links here); nopCommerce's admin sign-in and permissions apply.
        Map("Admin.ProductBySku", "admin/headless/product-by-sku/{sku}", "HeadlessAdmin", "ProductBySku", AreaNames.ADMIN);
    }

    public int Priority => 0;
}
