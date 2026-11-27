using System.Globalization;
using System.Transactions;
using Microsoft.Extensions.Logging;
using Nop.Core.Caching;
using Nop.Core.Domain.Catalog;
using Nop.Core.Domain.Common;
using Nop.Core.Domain.Media;
using Nop.Core.Infrastructure;
using Nop.Data;
using Nop.Plugin.Misc.Headless.Models;
using Nop.Services.Catalog;
using Nop.Services.Common;
using Nop.Services.Media;
using SkiaSharp;

namespace Nop.Plugin.Misc.Headless.Services;

/// <summary>
/// <see cref="Count"/> deterministic demo products (fixed seed): developer gear in ten categories, each with
/// category-specific specs and performance stats (rating, reviews, units sold, return rate, stock). The same SKUs and
/// values on every install; <see cref="SeedAsync"/> only creates the SKUs that are missing, so it is safe on every
/// container start. Product images are 30 photos in DemoImages/ (three per category, Unsplash License, credits in
/// DemoImages/CREDITS.tsv), stored once as pictures and shared by the products.
/// </summary>
public class DemoCatalog(
    IRepository<Product> productRepository,
    IRepository<ProductCategory> productCategoryRepository,
    IRepository<ProductManufacturer> productManufacturerRepository,
    IRepository<ProductPicture> productPictureRepository,
    IRepository<GenericAttribute> genericAttributeRepository,
    IRepository<Category> categoryRepository,
    IRepository<Manufacturer> manufacturerRepository,
    IRepository<Picture> pictureRepository,
    ICategoryService categoryService,
    ICategoryTemplateService categoryTemplateService,
    IManufacturerService manufacturerService,
    IManufacturerTemplateService manufacturerTemplateService,
    IProductTemplateService productTemplateService,
    IPictureService pictureService,
    IGenericAttributeService genericAttributeService,
    INopFileProvider fileProvider,
    IStaticCacheManager staticCacheManager,
    ILogger<DemoCatalog> logger)
{
    public const int Count = 2000;

    private const int Seed = 20261029;
    private const int BatchSize = 200;
    private const int ImagesPerCategory = 3;
    private static readonly DateOnly ReferenceDate = new(2026, 10, 1);

    private static readonly string[] Brands =
    [
        "Arcfield", "Bitforge", "Corewave", "Driftline", "Ember Labs", "Fluxpoint",
        "Gridstone", "Halcyon", "Ionix", "Juniper", "Keystone", "Lumen",
    ];

    private record CategoryInfo(string Noun, string[] Series, int MinPrice, int MaxPrice, int MinWeight, int MaxWeight);

    private static readonly (string Name, CategoryInfo Info)[] Categories =
    [
        ("Laptops", new("laptop", ["Aero", "Pro", "Studio", "Air", "Edge", "Flex", "Nomad", "Titan"], 699, 3499, 1100, 2600)),
        ("Monitors", new("monitor", ["View", "Vista", "Canvas", "Prism", "Horizon", "Pixel"], 159, 1899, 3200, 9800)),
        ("Keyboards", new("keyboard", ["Type", "Tactile", "Keys", "Board", "Glide", "Strike"], 39, 349, 450, 1300)),
        ("Mice", new("mouse", ["Glide", "Swift", "Point", "Orbit", "Dart", "Pulse"], 19, 179, 49, 140)),
        ("Headphones", new("pair of headphones", ["Sonic", "Quiet", "Studio", "Pulse", "Echo", "Wave"], 49, 549, 180, 390)),
        ("Docks & Hubs", new("dock", ["Port", "Hub", "Dock", "Bridge", "Link", "Station"], 29, 399, 80, 700)),
        ("Desk Chairs", new("desk chair", ["Ergo", "Posture", "Task", "Lounge", "Support", "Balance"], 149, 1599, 14000, 28000)),
        ("Standing Desks", new("standing desk", ["Rise", "Lift", "Elevate", "Summit", "Stand", "Motion"], 299, 1499, 25000, 55000)),
        ("Webcams", new("webcam", ["Cam", "Vision", "Lens", "Frame", "Focus", "Stream"], 39, 299, 70, 180)),
        ("Microphones", new("microphone", ["Voice", "Cast", "Podium", "Vocal", "Signal", "Tone"], 49, 399, 250, 900)),
    ];

    // One seed at a time: concurrent calls would both see the same SKUs as missing.
    private static readonly SemaphoreSlim SeedLock = new(1, 1);

    public record DemoProduct(
        string Sku,
        string Title,
        string Category,
        string Brand,
        decimal Price,
        int Stock,
        IReadOnlyList<ProductSpec> Specs,
        double Rating,
        int ReviewCount,
        int UnitsSold,
        double ReturnRate,
        int WeightGrams,
        int WarrantyMonths,
        DateOnly ReleaseDate,
        int Image,
        string Description);

    /// <summary>Creates the missing demo products; returns how many were created.</summary>
    public async Task<int> SeedAsync()
    {
        await SeedLock.WaitAsync();
        try
        {
            return await CreateMissingAsync();
        }
        finally
        {
            SeedLock.Release();
        }
    }

    private async Task<int> CreateMissingAsync()
    {
        var images = await ImagesAsync();
        var existing = (await productRepository.GetAllAsync(query => query.Where(p => !p.Deleted).Select(p => new Product { Sku = p.Sku })))
            .Select(p => p.Sku)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = Generate().Where(p => !existing.Contains(p.Sku)).ToList();
        if (missing.Count == 0)
        {
            logger.LogInformation("Demo catalog complete ({Count} products)", Count);
            return 0;
        }

        logger.LogInformation("Creating {Count} demo products", missing.Count);
        var categories = await CategoriesAsync();
        var brands = await ManufacturersAsync();
        var templateId = (await productTemplateService.GetAllProductTemplatesAsync())
            .OrderBy(t => t.ViewPath == "ProductTemplate.Simple" ? 0 : 1).ThenBy(t => t.DisplayOrder).First().Id;

        for (var start = 0; start < missing.Count; start += BatchSize)
        {
            var batch = missing.Skip(start).Take(BatchSize).ToList();
            await InsertBatchAsync(batch, templateId, categories, brands, images);
            logger.LogInformation("  {Done}/{Total}", start + batch.Count, missing.Count);
        }

        // The batches bypass the entity events that would evict cached catalog data.
        await staticCacheManager.ClearAsync();
        logger.LogInformation("Created {Count} demo products", missing.Count);
        return missing.Count;
    }

    /// <summary>
    /// One batch in one transaction, so a product never exists without its category, brand, picture and details
    /// (a re-seed would skip it). Bulk inserts do not return ids, so the products are read back by SKU.
    /// </summary>
    private async Task InsertBatchAsync(
        IReadOnlyList<DemoProduct> batch, int templateId, Dictionary<string, int> categories, Dictionary<string, int> brands,
        Dictionary<string, int[]> images)
    {
        using var scope = new TransactionScope(TransactionScopeOption.Required,
            new TransactionOptions { IsolationLevel = IsolationLevel.ReadCommitted }, TransactionScopeAsyncFlowOption.Enabled);

        var now = DateTime.UtcNow;
        await productRepository.InsertAsync([.. batch.Select(p => new Product
        {
            ProductType = ProductType.SimpleProduct,
            VisibleIndividually = true,
            Name = p.Title,
            Sku = p.Sku,
            FullDescription = p.Description,
            ProductTemplateId = templateId,
            Price = p.Price,
            IsShipEnabled = false,
            IsTaxExempt = true,
            ManageInventoryMethod = ManageInventoryMethod.ManageStock,
            StockQuantity = p.Stock,
            DisplayStockAvailability = true,
            LowStockActivity = LowStockActivity.Nothing,
            BackorderMode = BackorderMode.NoBackorders,
            OrderMinimumQuantity = 1,
            OrderMaximumQuantity = 10000,
            Weight = p.WeightGrams / 1000m,
            Published = true,
            CreatedOnUtc = now,
            UpdatedOnUtc = now,
        })], publishEvent: false);

        var skus = batch.Select(p => p.Sku).ToArray();
        var ids = (await productRepository.GetAllAsync(query => query.Where(p => !p.Deleted && skus.Contains(p.Sku))))
            .GroupBy(p => p.Sku)
            .ToDictionary(g => g.Key, g => g.Min(p => p.Id));

        await productCategoryRepository.InsertAsync(
            [.. batch.Select(p => new ProductCategory { ProductId = ids[p.Sku], CategoryId = categories[p.Category] })], publishEvent: false);
        await productManufacturerRepository.InsertAsync(
            [.. batch.Select(p => new ProductManufacturer { ProductId = ids[p.Sku], ManufacturerId = brands[p.Brand] })], publishEvent: false);
        await productPictureRepository.InsertAsync(
            [.. batch.Select(p => new ProductPicture { ProductId = ids[p.Sku], PictureId = images[p.Category][p.Image] })], publishEvent: false);
        await genericAttributeRepository.InsertAsync([.. batch.Select(p => new GenericAttribute
        {
            EntityId = ids[p.Sku],
            KeyGroup = nameof(Product),
            Key = HeadlessDefaults.DetailsAttribute,
            Value = new ProductDetails(p.Specs, p.Rating, p.ReviewCount, p.UnitsSold, p.ReturnRate, p.WeightGrams, p.WarrantyMonths, p.ReleaseDate).ToJson(),
            StoreId = 0,
            CreatedOrUpdatedDateUTC = now,
        })], publishEvent: false);

        scope.Complete();
    }

    /// <summary>The full demo catalog, in SKU order (DG00001..). Pure function of the seed.</summary>
    public static IReadOnlyList<DemoProduct> Generate()
    {
        var r = new Random(Seed);
        var products = new List<DemoProduct>(Count);
        for (var i = 0; i < Count; i++)
        {
            var (category, info) = Categories[i % Categories.Length];
            var brand = Pick(r, Brands);
            var (suffix, specs) = Specs(r, category);
            var title = $"{brand} {Pick(r, info.Series)} {suffix}";

            // Ratings cluster around 4.2; popular products have more reviews, sales follow reviews, poor ratings return more.
            var rating = Round1(Math.Min(5.0, Math.Max(2.5, 2.9 + 2.1 * (Float(r, 0, 1) + Float(r, 0, 1)) / 2 + Float(r, -0.3, 0.3))));
            var reviews = (int)Math.Floor(Math.Exp(Float(r, 0, Math.Log(6000)))) - 1;
            var sold = reviews * Int(r, 8, 25) + Int(r, 0, 500);
            var returns = Round1(Float(r, 0.4, 4.5) + (5 - rating) * Float(r, 0.5, 2.0));
            var price = Int(r, info.MinPrice, info.MaxPrice);
            var released = ReferenceDate.AddDays(-Int(r, 0, 5 * 365));
            var cents = price < 100 ? "99" : Pick(r, ["00", "49", "99"]);
            var stock = Int(r, 1, 10) == 1 ? 0 : Int(r, 1, 400);
            var weight = Int(r, info.MinWeight, info.MaxWeight);
            var warranty = category is "Desk Chairs" or "Standing Desks" ? Pick(r, [36, 60, 120]) : Pick(r, [12, 24, 36]);
            var image = Int(r, 0, ImagesPerCategory - 1);

            products.Add(new DemoProduct(
                $"DG{i + 1:D5}",
                title,
                category,
                brand,
                decimal.Parse($"{price}.{cents}", CultureInfo.InvariantCulture),
                stock,
                specs,
                rating,
                reviews,
                sold,
                returns,
                weight,
                warranty,
                released,
                image,
                Description(r, title, info.Noun, specs)));
        }

        return products;
    }

    /// <summary>(title suffix, spec rows) for one product of the category.</summary>
    private static (string Suffix, ProductSpec[] Specs) Specs(Random r, string category)
    {
        static ProductSpec S(string label, object value, string? unit = null) =>
            new(label, Convert.ToString(value, CultureInfo.InvariantCulture)!, unit);
        T P<T>(T[] values) => Pick(r, values);
        string Yes() => Int(r, 0, 1) == 1 ? "Yes" : "No";

        switch (category)
        {
            case "Laptops":
            {
                var size = P([13, 14, 15, 16]);
                return (size.ToString(CultureInfo.InvariantCulture), [
                    S("Processor", P(["Ryzen 7 8840U", "Ryzen 9 8945HS", "Core Ultra 7 155H", "Core Ultra 9 185H", "Snapdragon X Elite", "Snapdragon X Plus"])),
                    S("Memory", P([8, 16, 32, 64]), "GB"),
                    S("Storage", P([256, 512, 1024, 2048, 4096]), "GB"),
                    S("Display size", size, "in"),
                    S("Resolution", P(["1920 × 1200", "2560 × 1600", "2880 × 1800", "3200 × 2000", "3840 × 2400"])),
                    S("Refresh rate", P([60, 90, 120, 144, 165]), "Hz"),
                    S("Battery", Int(r, 50, 99), "Wh"),
                    S("Ports", P(["2× USB-C", "2× USB-C, 1× USB-A, HDMI", "3× Thunderbolt 4, SD", "2× Thunderbolt 4, 2× USB-A, HDMI, RJ45"])),
                    S("Operating system", P(["Windows 11 Pro", "Windows 11 Home", "Ubuntu 24.04 LTS", "No OS"])),
                    S("Backlit keyboard", Yes()),
                ]);
            }

            case "Monitors":
            {
                var size = P([24, 27, 32, 34, 38, 42]);
                return (size.ToString(CultureInfo.InvariantCulture) + P(["Q", "U", "W", "X"]), [
                    S("Screen size", size, "in"),
                    S("Resolution", P(["1920 × 1080", "2560 × 1440", "3440 × 1440", "3840 × 2160", "5120 × 2160"])),
                    S("Panel", P(["IPS", "OLED", "VA", "Mini-LED"])),
                    S("Refresh rate", P([60, 75, 120, 144, 165, 240]), "Hz"),
                    S("Response time", P(["0.03", "1", "2", "4", "5"]), "ms"),
                    S("Brightness", P([250, 300, 350, 400, 600, 1000]), "nits"),
                    S("HDR", P(["None", "HDR400", "HDR600", "HDR1000", "True Black 400"])),
                    S("USB-C power delivery", P([0, 65, 90, 96]), "W"),
                    S("Inputs", P(["2× HDMI, DisplayPort", "HDMI, DisplayPort, USB-C", "2× HDMI, DisplayPort, USB-C, KVM"])),
                    S("VESA mount", P(["100 × 100", "75 × 75", "None"])),
                ]);
            }

            case "Keyboards":
                return (P(["K65", "K75", "TKL", "Split", "LP", "Ergo"]), [
                    S("Layout", P(["Full size", "Tenkeyless", "75%", "65%", "Split"])),
                    S("Switches", P(["Linear red", "Tactile brown", "Clicky blue", "Low-profile tactile", "Optical linear"])),
                    S("Hot-swappable", Yes()),
                    S("Connectivity", P(["USB-C", "Bluetooth + 2.4 GHz", "Bluetooth + USB-C", "Tri-mode"])),
                    S("Battery", P([0, 2000, 4000]), "mAh"),
                    S("Backlight", P(["None", "White", "RGB"])),
                    S("Keycaps", P(["ABS", "PBT double-shot", "PBT dye-sub"])),
                    S("Polling rate", P([125, 1000, 4000, 8000]), "Hz"),
                ]);

            case "Mice":
                return (P(["M1", "M3", "M5", "Pro", "Lite", "Ultra"]), [
                    S("Sensor", Int(r, 8, 30) * 1000, "DPI"),
                    S("Polling rate", P([125, 1000, 4000, 8000]), "Hz"),
                    S("Buttons", Int(r, 3, 12)),
                    S("Connectivity", P(["USB", "Bluetooth", "Bluetooth + 2.4 GHz"])),
                    S("Battery life", P([0, 70, 120, 250]), "h"),
                    S("Grip", P(["Palm", "Claw", "Fingertip", "Vertical"])),
                    S("Ambidextrous", Yes()),
                ]);

            case "Headphones":
                return (P(["100", "300", "500", "700", "Pro", "Max"]), [
                    S("Type", P(["Over-ear", "On-ear", "In-ear"])),
                    S("Noise cancelling", P(["None", "Hybrid ANC", "Adaptive ANC"])),
                    S("Battery life", Int(r, 20, 60), "h"),
                    S("Codecs", P(["SBC, AAC", "SBC, AAC, LDAC", "SBC, AAC, aptX Adaptive"])),
                    S("Driver size", P([10, 40, 50]), "mm"),
                    S("Microphones", Int(r, 2, 8)),
                    S("Multipoint", Yes()),
                    S("Water resistance", P(["None", "IPX4", "IP54"])),
                ]);

            case "Docks & Hubs":
                return (P(["7-in-1", "9-in-1", "11-in-1", "13-in-1", "TB4", "TB5"]), [
                    S("Host connection", P(["USB-C", "Thunderbolt 4", "Thunderbolt 5"])),
                    S("Power delivery", P([60, 85, 96, 100, 140]), "W"),
                    S("External displays", Int(r, 1, 3)),
                    S("Max resolution", P(["4K60", "4K144", "8K30"])),
                    S("USB-A ports", Int(r, 2, 4)),
                    S("USB-C ports", Int(r, 1, 4)),
                    S("Ethernet", P(["None", "1 GbE", "2.5 GbE"])),
                    S("Card reader", P(["None", "SD", "SD + microSD"])),
                ]);

            case "Desk Chairs":
                return (P(["S", "M", "L", "XL", "Plus", "Elite"]), [
                    S("Max load", Int(r, 110, 160), "kg"),
                    S("Seat height", P(["42–52", "45–55", "47–57"]), "cm"),
                    S("Armrests", P(["2D", "3D", "4D"])),
                    S("Lumbar support", P(["Fixed", "Adjustable", "Dynamic"])),
                    S("Material", P(["Mesh", "Fabric", "Leather", "Mesh + fabric"])),
                    S("Recline", Int(r, 105, 135), "°"),
                    S("Headrest", Yes()),
                ]);

            case "Standing Desks":
            {
                var width = P([120, 140, 160, 180]);
                return (width.ToString(CultureInfo.InvariantCulture), [
                    S("Top width", width, "cm"),
                    S("Top depth", P([60, 70, 80]), "cm"),
                    S("Height range", P(["62–127", "65–130", "60–125"]), "cm"),
                    S("Motors", P([1, 2])),
                    S("Max load", Int(r, 70, 160), "kg"),
                    S("Lift speed", Int(r, 25, 45), "mm/s"),
                    S("Memory presets", Int(r, 2, 4)),
                    S("Noise level", Int(r, 38, 50), "dB"),
                ]);
            }

            case "Webcams":
                return (P(["C1", "C2", "HD", "4K", "Pro", "Stream"]), [
                    S("Video", P(["1080p30", "1080p60", "4K30"])),
                    S("Field of view", Int(r, 65, 95), "°"),
                    S("Focus", P(["Fixed focus", "Autofocus", "Autofocus + AI framing"])),
                    S("Microphones", P([1, 2, 4])),
                    S("Privacy shutter", Yes()),
                    S("HDR", Yes()),
                    S("Mount", P(["Clip", "Clip + tripod thread"])),
                ]);

            default:
                return (P(["One", "Duo", "Pro", "X", "Mini", "Studio"]), [
                    S("Capsule", P(["Dynamic", "Condenser"])),
                    S("Polar pattern", P(["Cardioid", "Supercardioid", "Multi-pattern"])),
                    S("Connection", P(["USB-C", "XLR", "USB-C + XLR"])),
                    S("Sample rate", P(["48 kHz / 24-bit", "96 kHz / 24-bit", "192 kHz / 32-bit float"])),
                    S("Frequency response", P(["50 Hz–15 kHz", "20 Hz–20 kHz"])),
                    S("Headphone output", Yes()),
                    S("Gain control", P(["Analog", "Digital", "Automatic"])),
                ]);
        }
    }

    private static string Description(Random r, string title, string noun, IReadOnlyList<ProductSpec> specs)
    {
        string[] openers =
        [
            "The {0} is a {1} built for long days at the desk.",
            "Meet the {0}: a {1} that stays out of your way so you can focus on the work.",
            "The {0} is the {1} we reach for when a setup has to just work.",
            "Designed with developers in mind, the {0} is a {1} with no compromises where it matters.",
        ];
        string[] closers =
        [
            "It ships with everything you need to get started, and firmware updates keep it current.",
            "Backed by a straightforward warranty and support that answers.",
            "Pair it with the rest of your setup for a desk that feels like one system.",
        ];
        var lines = specs.Take(4).Select(s => $"- **{s.Label}:** {s.Value}{(string.IsNullOrEmpty(s.Unit) ? "" : " " + s.Unit)}");
        var opener = string.Format(CultureInfo.InvariantCulture, Pick(r, openers), title, noun);
        return opener + " " + Pick(r, closers) + "\n\n## Highlights\n\n" + string.Join("\n", lines) + "\n";
    }

    /// <summary>Category ids by name, creating the categories that are missing.</summary>
    private async Task<Dictionary<string, int>> CategoriesAsync()
    {
        var templateId = (await categoryTemplateService.GetAllCategoryTemplatesAsync()).First().Id;
        var ids = new Dictionary<string, int>();
        foreach (var (name, order) in Categories.Select((c, i) => (c.Name, i)))
        {
            var category = (await categoryRepository.GetAllAsync(query => query.Where(c => !c.Deleted && c.Name == name).OrderBy(c => c.Id)))
                .FirstOrDefault();
            if (category is null)
            {
                category = new Category
                {
                    Name = name,
                    CategoryTemplateId = templateId,
                    PageSize = 6,
                    AllowCustomersToSelectPageSize = true,
                    PageSizeOptions = "6, 3, 9",
                    PriceRangeFiltering = true,
                    Published = true,
                    DisplayOrder = order,
                    CreatedOnUtc = DateTime.UtcNow,
                    UpdatedOnUtc = DateTime.UtcNow,
                };
                await categoryService.InsertCategoryAsync(category);
            }

            ids[name] = category.Id;
        }

        return ids;
    }

    /// <summary>Manufacturer (brand) ids by name, creating the manufacturers that are missing.</summary>
    private async Task<Dictionary<string, int>> ManufacturersAsync()
    {
        var templateId = (await manufacturerTemplateService.GetAllManufacturerTemplatesAsync()).First().Id;
        var ids = new Dictionary<string, int>();
        foreach (var (name, order) in Brands.Select((b, i) => (b, i)))
        {
            var manufacturer = (await manufacturerRepository.GetAllAsync(query => query.Where(m => !m.Deleted && m.Name == name).OrderBy(m => m.Id)))
                .FirstOrDefault();
            if (manufacturer is null)
            {
                manufacturer = new Manufacturer
                {
                    Name = name,
                    ManufacturerTemplateId = templateId,
                    PageSize = 6,
                    AllowCustomersToSelectPageSize = true,
                    PageSizeOptions = "6, 3, 9",
                    PriceRangeFiltering = true,
                    Published = true,
                    DisplayOrder = order,
                    CreatedOnUtc = DateTime.UtcNow,
                    UpdatedOnUtc = DateTime.UtcNow,
                };
                await manufacturerService.InsertManufacturerAsync(manufacturer);
            }

            ids[name] = manufacturer.Id;
        }

        return ids;
    }

    /// <summary>
    /// The product photos: category => picture ids. Created from DemoImages/ once (found again by their SEO file
    /// name), with their size as a generic attribute since pictures have no dimensions.
    /// </summary>
    private async Task<Dictionary<string, int[]>> ImagesAsync()
    {
        var directory = fileProvider.MapPath("~/Plugins/Misc.Headless/DemoImages");
        var ids = new Dictionary<string, int[]>();
        foreach (var (category, _) in Categories)
        {
            var pictures = new int[ImagesPerCategory];
            for (var v = 1; v <= ImagesPerCategory; v++)
            {
                // "Docks & Hubs" -> "docks--hubs-1", the file names of the photos.
                var name = $"{category.ToLowerInvariant().Replace(" ", "-").Replace("&", "")}-{v}";
                var picture = (await pictureRepository.GetAllAsync(query => query.Where(p => p.SeoFilename == name).OrderBy(p => p.Id)))
                    .FirstOrDefault();
                if (picture is null)
                {
                    var bytes = await File.ReadAllBytesAsync(Path.Combine(directory, name + ".jpg"));
                    picture = await pictureService.InsertPictureAsync(bytes, "image/jpeg", name, validateBinary: false);
                    using var codec = SKCodec.Create(new MemoryStream(bytes));
                    if (codec is not null)
                    {
                        await genericAttributeService.SaveAttributeAsync(picture, HeadlessDefaults.SizeAttribute, $"{codec.Info.Width}x{codec.Info.Height}");
                    }
                }

                pictures[v - 1] = picture.Id;
            }

            ids[category] = pictures;
        }

        return ids;
    }

    private static T Pick<T>(Random r, T[] values) => values[r.Next(values.Length)];

    /// <summary>Uniform integer in [min, max] (both inclusive, like PHP's Randomizer::getInt).</summary>
    private static int Int(Random r, int min, int max) => r.Next(min, max + 1);

    /// <summary>Uniform float in [min, max).</summary>
    private static double Float(Random r, double min, double max) => min + r.NextDouble() * (max - min);

    private static double Round1(double value) => Math.Round(value, 1, MidpointRounding.AwayFromZero);
}
