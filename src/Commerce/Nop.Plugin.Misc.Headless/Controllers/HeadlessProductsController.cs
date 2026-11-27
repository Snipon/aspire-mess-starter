using LinqToDB;
using Microsoft.AspNetCore.Mvc;
using Nop.Core.Domain.Catalog;
using Nop.Data;
using Nop.Plugin.Misc.Headless.Models;
using Nop.Plugin.Misc.Headless.Services;
using Nop.Services.Catalog;

namespace Nop.Plugin.Misc.Headless.Controllers;

/// <summary>The catalog: published products by SKU, the health check and the demo catalog seed.</summary>
public class HeadlessProductsController(
    IRepository<Product> productRepository,
    IProductService productService,
    ProductExporter exporter,
    DemoCatalog demoCatalog) : HeadlessController
{
    private const int MaxLimit = 200;

    /// <summary>Liveness for Aspire and the API's status page; no key needed, reveals nothing but the product count.</summary>
    [HttpGet]
    public async Task<IActionResult> Health() =>
        Json(new { status = "ok", products = await productRepository.Table.CountAsync(p => !p.Deleted) });

    [HttpGet]
    public async Task<IActionResult> List()
    {
        if (Denied() is { } denied)
        {
            return denied;
        }

        var offset = Math.Max(0, QueryInt("offset", 0));
        var limit = Math.Clamp(QueryInt("limit", 100), 1, MaxLimit);
        var query = productRepository.Table.Where(p => p.Published && !p.Deleted && p.Sku != null && p.Sku != "");
        var total = await AsyncExtensions.CountAsync(query);
        var products = await query.OrderBy(p => p.Id).Skip(offset).Take(limit).ToListAsync();
        return Json(new Page<ProductJson>(total, offset, await exporter.ExportAsync(products)));
    }

    [HttpGet]
    public async Task<IActionResult> Get(string sku)
    {
        if (Denied() is { } denied)
        {
            return denied;
        }

        var product = await productService.GetProductBySkuAsync(sku);
        return product is { Published: true }
            ? Json(await exporter.ExportAsync(product))
            : Error(404, "not_found", $"No product with SKU '{sku}'.");
    }

    /// <summary>Creates the missing demo products (the container entrypoint calls this when DEMO_CONTENT=true).</summary>
    [HttpPost]
    public async Task<IActionResult> Seed()
    {
        if (Denied() is { } denied)
        {
            return denied;
        }

        return Json(new { created = await demoCatalog.SeedAsync() });
    }
}
