using Microsoft.AspNetCore.Mvc;
using Nop.Services.Catalog;
using Nop.Services.Security;
using Nop.Web.Framework;
using Nop.Web.Framework.Controllers;
using Nop.Web.Framework.Mvc.Filters;

namespace Nop.Plugin.Misc.Headless.Controllers;

/// <summary>Admin shortcuts for the website's staff bar, which knows products by SKU only (not by nopCommerce id).</summary>
[Area(AreaNames.ADMIN)]
[AuthorizeAdmin]
public class HeadlessAdminController(IProductService productService) : BasePluginController
{
    /// <summary>Redirects to the edit page of the product with this SKU.</summary>
    [HttpGet]
    [CheckPermission(StandardPermission.Catalog.PRODUCTS_VIEW)]
    public async Task<IActionResult> ProductBySku(string sku)
    {
        var product = await productService.GetProductBySkuAsync(sku);
        return product is null ? NotFound() : RedirectToAction("Edit", "Product", new { id = product.Id, area = AreaNames.ADMIN });
    }
}
