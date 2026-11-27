using System.Globalization;
using System.Text.RegularExpressions;
using Nop.Core.Domain.Catalog;
using Nop.Core.Domain.Common;
using Nop.Core.Domain.Directory;
using Nop.Core.Domain.Media;
using Nop.Data;
using Nop.Plugin.Misc.Headless.Models;
using Nop.Services.Catalog;
using Nop.Services.Directory;
using Nop.Services.Media;

namespace Nop.Plugin.Misc.Headless.Services;

/// <summary>
/// The JSON shape of a product for the API: the SKU identifies the product, category and brand are its first category
/// and manufacturer, the image its first picture (URL relative to this site; the API makes it absolute), and specs and
/// stats come from <see cref="ProductDetails"/>. Exports a page of products with a handful of queries.
/// </summary>
public partial class ProductExporter(
    IRepository<ProductCategory> productCategoryRepository,
    IRepository<Category> categoryRepository,
    IRepository<ProductManufacturer> productManufacturerRepository,
    IRepository<Manufacturer> manufacturerRepository,
    IRepository<ProductPicture> productPictureRepository,
    IRepository<Picture> pictureRepository,
    IRepository<GenericAttribute> genericAttributeRepository,
    IPictureService pictureService,
    IProductService productService,
    ICurrencyService currencyService,
    CurrencySettings currencySettings)
{
    public async Task<ProductJson> ExportAsync(Product product) => (await ExportAsync([product]))[0];

    /// <summary>The products' JSON, in the order given.</summary>
    public async Task<IReadOnlyList<ProductJson>> ExportAsync(IReadOnlyList<Product> products)
    {
        if (products.Count == 0)
        {
            return [];
        }

        var ids = products.Select(p => p.Id).Distinct().ToArray();
        var currency = await CurrencyCodeAsync();

        var categoryIds = First(await productCategoryRepository.GetAllAsync(query => query.Where(pc => ids.Contains(pc.ProductId))),
            pc => pc.ProductId, pc => pc.DisplayOrder, pc => pc.Id, pc => pc.CategoryId);
        var categoryNames = (await categoryRepository.GetByIdsAsync([.. categoryIds.Values.Distinct()], includeDeleted: false))
            .ToDictionary(c => c.Id, c => c.Name);

        var manufacturerIds = First(await productManufacturerRepository.GetAllAsync(query => query.Where(pm => ids.Contains(pm.ProductId))),
            pm => pm.ProductId, pm => pm.DisplayOrder, pm => pm.Id, pm => pm.ManufacturerId);
        var manufacturerNames = (await manufacturerRepository.GetByIdsAsync([.. manufacturerIds.Values.Distinct()], includeDeleted: false))
            .ToDictionary(m => m.Id, m => m.Name);

        var pictureIds = First(await productPictureRepository.GetAllAsync(query => query.Where(pp => ids.Contains(pp.ProductId))),
            pp => pp.ProductId, pp => pp.DisplayOrder, pp => pp.Id, pp => pp.PictureId);
        var images = await ImagesAsync([.. pictureIds.Values.Distinct()]);

        var details = (await AttributesAsync(nameof(Product), HeadlessDefaults.DetailsAttribute, ids))
            .ToDictionary(pair => pair.Key, pair => ProductDetails.Parse(pair.Value));

        var exported = new List<ProductJson>(products.Count);
        foreach (var product in products)
        {
            var d = details.GetValueOrDefault(product.Id, ProductDetails.Empty);
            var image = pictureIds.TryGetValue(product.Id, out var pictureId) && images.TryGetValue(pictureId, out var i) ? i : null;
            exported.Add(new ProductJson(
                product.Sku,
                Slug(product.Name, product.Sku),
                product.Name,
                product.FullDescription ?? string.Empty,
                categoryIds.TryGetValue(product.Id, out var categoryId) ? categoryNames.GetValueOrDefault(categoryId) : null,
                manufacturerIds.TryGetValue(product.Id, out var manufacturerId) ? manufacturerNames.GetValueOrDefault(manufacturerId) : null,
                image is null ? null : image with { Alt = string.IsNullOrEmpty(image.Alt) ? product.Name : image.Alt },
                ToMoney(product.Price, currency),
                await StockAsync(product),
                d.Specs ?? [],
                new ProductStats(d.Rating, d.ReviewCount, d.UnitsSold, d.ReturnRate),
                d.WeightGrams,
                d.WarrantyMonths,
                d.ReleaseDate,
                new DateTimeOffset(DateTime.SpecifyKind(product.UpdatedOnUtc, DateTimeKind.Utc))));
        }

        return exported;
    }

    /// <summary>What can be sold: the tracked stock quantity (0 for products whose inventory is not tracked).</summary>
    public Task<int> StockAsync(Product product) => productService.GetTotalStockQuantityAsync(product);

    public async Task<string> CurrencyCodeAsync() =>
        (await currencyService.GetCurrencyByIdAsync(currencySettings.PrimaryStoreCurrencyId))?.CurrencyCode ?? "USD";

    public static Money ToMoney(decimal amount, string currency) =>
        new(amount.ToString("F2", CultureInfo.InvariantCulture), currency);

    /// <summary>"Arcfield Aero 14" + "DG00042" -> "arcfield-aero-14-dg00042": readable, and unique because it ends in the SKU.</summary>
    public static string Slug(string title, string sku) =>
        NonAlphanumeric().Replace((title ?? string.Empty).ToLowerInvariant(), "-").Trim('-') + "-" + sku.ToLowerInvariant();

    /// <summary>Generic attribute values of one key by entity id (store-independent values only).</summary>
    public async Task<Dictionary<int, string>> AttributesAsync(string keyGroup, string key, IReadOnlyCollection<int> entityIds)
    {
        if (entityIds.Count == 0)
        {
            return [];
        }

        var rows = await genericAttributeRepository.GetAllAsync(query => query
            .Where(a => a.KeyGroup == keyGroup && a.Key == key && a.StoreId == 0 && entityIds.Contains(a.EntityId)));
        return rows.GroupBy(a => a.EntityId).ToDictionary(g => g.Key, g => g.OrderByDescending(a => a.Id).First().Value);
    }

    private async Task<Dictionary<int, ProductImage>> ImagesAsync(IList<int> pictureIds)
    {
        var sizes = await AttributesAsync(nameof(Picture), HeadlessDefaults.SizeAttribute, [.. pictureIds]);
        var images = new Dictionary<int, ProductImage>();
        foreach (var picture in await pictureRepository.GetByIdsAsync(pictureIds))
        {
            var (url, _) = await pictureService.GetPictureUrlAsync(picture, showDefaultPicture: false);
            if (string.IsNullOrEmpty(url))
            {
                continue;
            }

            int? width = null, height = null;
            if (sizes.GetValueOrDefault(picture.Id)?.Split('x') is [var w, var h] && int.TryParse(w, out var pw) && int.TryParse(h, out var ph))
            {
                (width, height) = (pw, ph);
            }

            images[picture.Id] = new ProductImage(
                Uri.TryCreate(url, UriKind.Absolute, out var absolute) ? absolute.PathAndQuery : url,
                width,
                height,
                picture.AltAttribute ?? string.Empty);
        }

        return images;
    }

    /// <summary>Per product, <paramref name="value"/> of its first mapping by display order.</summary>
    private static Dictionary<int, int> First<T>(
        IEnumerable<T> mappings, Func<T, int> productId, Func<T, int> displayOrder, Func<T, int> id, Func<T, int> value) =>
        mappings.GroupBy(productId).ToDictionary(g => g.Key, g => value(g.OrderBy(displayOrder).ThenBy(id).First()));

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NonAlphanumeric();
}
