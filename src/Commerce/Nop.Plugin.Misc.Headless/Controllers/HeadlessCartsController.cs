using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Transactions;
using LinqToDB;
using Microsoft.AspNetCore.Mvc;
using Nop.Core;
using Nop.Core.Caching;
using Nop.Core.Domain.Catalog;
using Nop.Core.Domain.Common;
using Nop.Core.Domain.Customers;
using Nop.Core.Domain.Orders;
using Nop.Data;
using Nop.Plugin.Misc.Headless.Models;
using Nop.Plugin.Misc.Headless.Services;
using Nop.Services.Catalog;
using Nop.Services.Common;
using Nop.Services.Customers;
using Nop.Services.Directory;
using Nop.Services.Orders;
using Nop.Services.Payments;

namespace Nop.Plugin.Misc.Headless.Controllers;

/// <summary>
/// Carts are nopCommerce guest customers, addressed by their customer GUID and guarded by a random token
/// (X-Cart-Token) that is only returned on creation and stored hashed as a customer attribute; their lines are the
/// customer's shopping cart items. Checkout runs the fake card check and places the order through nopCommerce's order
/// processing with this plugin as the payment method (which takes the items out of stock), adds the sold quantities
/// to the products' stats and closes the cart, all in one transaction. A checkout with a customer (the identity
/// provider's subject, see <see cref="Customers"/>) moves the lines to that customer first, so the order is theirs;
/// GET /headless/orders?customer= lists a customer's placed orders.
/// </summary>
public partial class HeadlessCartsController(
    ICustomerService customerService,
    IGenericAttributeService genericAttributeService,
    IShoppingCartService shoppingCartService,
    IProductService productService,
    IOrderProcessingService orderProcessingService,
    IAddressService addressService,
    ICountryService countryService,
    IRepository<Order> orderRepository,
    IRepository<OrderItem> orderItemRepository,
    IStoreContext storeContext,
    IWorkContext workContext,
    IStaticCacheManager staticCacheManager,
    ProductExporter exporter,
    Customers customers) : HeadlessController
{
    private const int MaxQuantity = 99;
    private const int MaxOrders = 50;

    [HttpPost]
    public async Task<IActionResult> Create()
    {
        if (Denied() is { } denied)
        {
            return denied;
        }

        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
        var cart = await customerService.InsertGuestCustomerAsync();
        await genericAttributeService.SaveAttributeAsync(cart, HeadlessDefaults.CartTokenAttribute, Sha256(token));
        return Json(Merge(new { token }, await CartJsonAsync(cart)), 201);
    }

    [HttpGet]
    public async Task<IActionResult> Get(string cart)
    {
        var (customer, error) = await LoadAsync(cart);
        return error ?? Json(await CartJsonAsync(customer!));
    }

    [HttpPost]
    public async Task<IActionResult> AddItem(string cart)
    {
        var (customer, error) = await LoadAsync(cart);
        if (error is not null)
        {
            return error;
        }

        var body = await BodyAsync();
        var quantity = body.Get("quantity").Int(1);
        if (quantity is < 1 or > MaxQuantity)
        {
            return Error(400, "invalid_quantity", $"Quantity must be between 1 and {MaxQuantity}.");
        }

        var sku = body.Get("sku").Text();
        var product = sku.Length == 0 ? null : await productService.GetProductBySkuAsync(sku);
        if (product is not { Published: true })
        {
            return Error(404, "product_not_found", "No published product with this SKU.");
        }

        var store = await storeContext.GetCurrentStoreAsync();
        var inCart = (await shoppingCartService.GetShoppingCartAsync(customer!, ShoppingCartType.ShoppingCart, store.Id, product.Id))
            .Sum(item => item.Quantity);
        if (await OutOfStockAsync(product, inCart + quantity) is { } outOfStock)
        {
            return outOfStock;
        }

        var warnings = await shoppingCartService.AddToCartAsync(customer!, product, ShoppingCartType.ShoppingCart, store.Id,
            quantity: quantity, addRequiredProducts: false);
        return warnings.Count > 0 ? Rejected(warnings) : Json(await CartJsonAsync(customer!));
    }

    [HttpPatch]
    public async Task<IActionResult> UpdateItem(string cart, string item)
    {
        var (customer, error) = await LoadAsync(cart);
        if (error is not null)
        {
            return error;
        }

        var line = await LineAsync(customer!, item);
        if (line is null)
        {
            return Error(404, "item_not_found", "No such item in this cart.");
        }

        var quantity = (await BodyAsync()).Get("quantity").Int(-1);
        if (quantity is < 0 or > MaxQuantity)
        {
            return Error(400, "invalid_quantity", $"Quantity must be between 0 and {MaxQuantity}.");
        }

        if (quantity == 0)
        {
            await shoppingCartService.DeleteShoppingCartItemAsync(line);
            return Json(await CartJsonAsync(customer!));
        }

        var product = await productService.GetProductByIdAsync(line.ProductId);
        if (await OutOfStockAsync(product, quantity) is { } outOfStock)
        {
            return outOfStock;
        }

        var warnings = await shoppingCartService.UpdateShoppingCartItemAsync(customer!, line.Id, line.AttributesXml,
            line.CustomerEnteredPrice, line.RentalStartDateUtc, line.RentalEndDateUtc, quantity);
        return warnings.Count > 0 ? Rejected(warnings) : Json(await CartJsonAsync(customer!));
    }

    [HttpDelete]
    public async Task<IActionResult> RemoveItem(string cart, string item)
    {
        var (customer, error) = await LoadAsync(cart);
        if (error is not null)
        {
            return error;
        }

        if (await LineAsync(customer!, item) is { } line)
        {
            await shoppingCartService.DeleteShoppingCartItemAsync(line);
        }

        return Json(await CartJsonAsync(customer!));
    }

    /// <summary>
    /// Body: email, name {given, family}, address {line1, line2?, locality, postalCode, administrativeArea?,
    /// countryCode}, card {number, expMonth, expYear, cvc}, customer {subject, email?} or null for a guest. 200 with
    /// the receipt; 400 with field errors; 402 when the card is declined; 409 when the cart is empty, an item is no
    /// longer in stock or nopCommerce refuses the order.
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> Checkout(string cart)
    {
        var (customer, error) = await LoadAsync(cart);
        if (error is not null)
        {
            return error;
        }

        var body = await BodyAsync();
        var email = body.Get("email").Text().Trim();
        var name = body.Get("name");
        var address = body.Get("address");
        var card = body.Get("card");
        var number = FakeCard.Normalize(card.Get("number").Text());
        var owner = body.Get("customer");
        var subject = owner.Get("subject").Text();
        if (owner.IsPresent() && !Customers.IsValidSubject(subject))
        {
            return Error(400, "invalid_customer", "The customer subject is missing or invalid.");
        }

        var errors = new Dictionary<string, string>();
        if (!CommonHelper.IsValidEmail(email))
        {
            errors["email"] = "Enter a valid email address.";
        }

        foreach (var (field, source) in new[] { ("given", name), ("family", name), ("line1", address), ("locality", address), ("postalCode", address) })
        {
            if (source.Get(field).Text().Trim().Length == 0)
            {
                errors[field] = "Required.";
            }
        }

        var countryCode = address.Get("countryCode").Text();
        if (!CountryCode().IsMatch(countryCode))
        {
            errors["countryCode"] = "Enter a two-letter country code.";
        }

        foreach (var (field, message) in FakeCard.Validate(number, card.Get("expMonth").Int(0), card.Get("expYear").Int(0), card.Get("cvc").Text()))
        {
            errors.TryAdd(field, message);
        }

        if (errors.Count > 0)
        {
            return Error(400, "invalid_checkout", "Some fields are missing or invalid.", new Dictionary<string, object?> { ["fields"] = errors });
        }

        var store = await storeContext.GetCurrentStoreAsync();
        var lines = await shoppingCartService.GetShoppingCartAsync(customer!, ShoppingCartType.ShoppingCart, store.Id);
        if (lines.Count == 0)
        {
            return Error(409, "empty_cart", "The cart is empty.");
        }

        foreach (var line in lines)
        {
            var product = await productService.GetProductByIdAsync(line.ProductId);
            if (await OutOfStockAsync(product, line.Quantity) is { } outOfStock)
            {
                return outOfStock;
            }
        }

        if (FakeCard.Decline(number) is { } decline)
        {
            return Error(402, decline.Code, decline.Message);
        }

        var last4 = number[^4..];
        var reference = $"FAKE-{Convert.ToHexString(RandomNumberGenerator.GetBytes(6))}-{last4}";
        var committed = false;
        try
        {
            Order order;
            using (var scope = new TransactionScope(TransactionScopeOption.Required,
                       new TransactionOptions { IsolationLevel = IsolationLevel.ReadCommitted }, TransactionScopeAsyncFlowOption.Enabled))
            {
                var buyer = customer!;
                if (owner.IsPresent())
                {
                    // The customer's own nopCommerce cart only ever holds a cart being checked out; drop leftovers.
                    buyer = await customers.FindOrCreateAsync(subject, owner.Get("email").IsPresent() ? owner.Get("email").Text() : email);
                    await shoppingCartService.ClearShoppingCartAsync(buyer, store.Id);
                    await shoppingCartService.MigrateShoppingCartAsync(customer!, buyer, includeCouponCodes: false);
                }

                var billing = new Address
                {
                    FirstName = name.Get("given").Text().Trim(),
                    LastName = name.Get("family").Text().Trim(),
                    Email = email,
                    Address1 = address.Get("line1").Text().Trim(),
                    Address2 = address.Get("line2").Text().Trim(),
                    City = address.Get("locality").Text().Trim(),
                    ZipPostalCode = address.Get("postalCode").Text().Trim(),
                    County = address.Get("administrativeArea").Text().Trim(),
                    CountryId = (await countryService.GetCountryByTwoLetterIsoCodeAsync(countryCode))?.Id,
                    CreatedOnUtc = DateTime.UtcNow,
                };
                await addressService.InsertAddressAsync(billing);
                await customerService.InsertCustomerAddressAsync(buyer, billing);
                buyer.BillingAddressId = billing.Id;
                await customerService.UpdateCustomerAsync(buyer);

                var payment = new ProcessPaymentRequest
                {
                    StoreId = store.Id,
                    CustomerId = buyer.Id,
                    PaymentMethodSystemName = HeadlessDefaults.SystemName,
                };
                payment.CustomValues[HeadlessDefaults.PaymentReferenceValue] = reference;
                var result = await orderProcessingService.PlaceOrderAsync(payment);
                if (!result.Success)
                {
                    return Error(409, "order_failed", string.Join(" ", result.Errors));
                }

                order = result.PlacedOrder;
                foreach (var item in await orderItemRepository.GetAllAsync(query => query.Where(i => i.OrderId == order.Id)))
                {
                    await AddUnitsSoldAsync(item.ProductId, item.Quantity);
                }

                await genericAttributeService.SaveAttributeAsync(customer!, HeadlessDefaults.CartClosedAttribute, true);
                scope.Complete();
            }

            committed = true;
            var receipt = new
            {
                orderNumber = order.CustomOrderNumber,
                placedAt = Utc(order.CreatedOnUtc),
                email,
                paymentReference = reference,
                cardLast4 = last4,
            };
            return Json(Merge(receipt, await OrderCartJsonAsync(cart, await orderItemRepository.GetAllAsync(query => query.Where(i => i.OrderId == order.Id)))));
        }
        catch (NopException exception)
        {
            // nopCommerce's own checks (cart warnings, billing country, ...) refused the order.
            return Error(409, "order_failed", exception.Message);
        }
        finally
        {
            if (!committed)
            {
                // Entities read inside the rolled back transaction may be cached with values that never committed.
                await staticCacheManager.ClearAsync();
            }
        }
    }

    /// <summary>
    /// GET /headless/orders?customer={subject}&amp;offset=&amp;limit=: the customer's placed orders, newest first; none for a
    /// customer who has never checked out.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> Orders()
    {
        if (Denied() is { } denied)
        {
            return denied;
        }

        var subject = Request.Query["customer"].ToString();
        if (!Customers.IsValidSubject(subject))
        {
            return Error(400, "invalid_customer", "The customer subject is missing or invalid.");
        }

        var offset = Math.Max(0, QueryInt("offset", 0));
        var limit = Math.Clamp(QueryInt("limit", 10), 1, MaxOrders);
        var customer = await customers.FindAsync(subject);
        if (customer is null)
        {
            return Json(new Page<JsonObject>(0, offset, []));
        }

        var query = orderRepository.Table.Where(o => o.CustomerId == customer.Id && !o.Deleted);
        var total = await AsyncExtensions.CountAsync(query);
        var orders = await query.OrderByDescending(o => o.CreatedOnUtc).ThenByDescending(o => o.Id).Skip(offset).Take(limit).ToListAsync();
        var orderIds = orders.Select(o => o.Id).ToArray();
        var items = (await orderItemRepository.GetAllAsync(q => q.Where(i => orderIds.Contains(i.OrderId)))).ToLookup(i => i.OrderId);

        var page = new List<JsonObject>(orders.Count);
        foreach (var order in orders)
        {
            var billing = await addressService.GetAddressByIdAsync(order.BillingAddressId);
            var summary = new
            {
                orderNumber = order.CustomOrderNumber,
                placedAt = Utc(order.CreatedOnUtc),
                state = order.OrderStatus switch
                {
                    OrderStatus.Complete => "completed",
                    OrderStatus.Cancelled => "canceled",
                    _ => "processing",
                },
                email = billing?.Email ?? customer.Email ?? string.Empty,
            };
            page.Add(Merge(summary, await OrderCartJsonAsync(order.OrderGuid.ToString(), [.. items[order.Id]])));
        }

        return Json(new Page<JsonObject>(total, offset, page));
    }

    /// <summary>
    /// The open cart addressed by <paramref name="id"/> if the token matches; otherwise the error response (404 for both
    /// unknown carts and wrong tokens, so carts cannot be probed). Makes the cart nopCommerce's current customer for the
    /// request, so its services never create a guest customer of their own.
    /// </summary>
    private async Task<(Customer? Cart, IActionResult? Error)> LoadAsync(string id)
    {
        if (Denied() is { } denied)
        {
            return (null, denied);
        }

        var customer = Guid.TryParse(id, out var guid) ? await customerService.GetCustomerByGuidAsync(guid) : null;
        var expected = customer is { Deleted: false }
            ? await genericAttributeService.GetAttributeAsync<string>(customer, HeadlessDefaults.CartTokenAttribute)
            : null;
        var actual = Sha256(Request.Headers["X-Cart-Token"].ToString());
        if (string.IsNullOrEmpty(expected) || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(actual)))
        {
            return (null, Error(404, "cart_not_found", "No such cart."));
        }

        if (await genericAttributeService.GetAttributeAsync<bool>(customer!, HeadlessDefaults.CartClosedAttribute))
        {
            return (null, Error(409, "cart_closed", "This cart has already been checked out."));
        }

        await workContext.SetCurrentCustomerAsync(customer);
        return (customer, null);
    }

    private async Task<ShoppingCartItem?> LineAsync(Customer customer, string id)
    {
        var store = await storeContext.GetCurrentStoreAsync();
        return (await shoppingCartService.GetShoppingCartAsync(customer, ShoppingCartType.ShoppingCart, store.Id))
            .FirstOrDefault(line => line.Id.ToString() == id);
    }

    private async Task<IActionResult?> OutOfStockAsync(Product? product, int wanted)
    {
        var available = product is null ? 0 : await exporter.StockAsync(product);
        return wanted > available
            ? Error(409, "out_of_stock", available == 0 ? "This product is out of stock." : $"Only {available} left in stock.",
                new Dictionary<string, object?> { ["sku"] = product?.Sku, ["available"] = available })
            : null;
    }

    private IActionResult Rejected(IList<string> warnings) => Error(409, "cart_rejected", string.Join(" ", warnings));

    private async Task AddUnitsSoldAsync(int productId, int quantity)
    {
        var product = await productService.GetProductByIdAsync(productId);
        if (product is null)
        {
            return;
        }

        var details = ProductDetails.Parse(await genericAttributeService.GetAttributeAsync<string>(product, HeadlessDefaults.DetailsAttribute));
        await genericAttributeService.SaveAttributeAsync(product, HeadlessDefaults.DetailsAttribute,
            (details with { UnitsSold = details.UnitsSold + quantity }).ToJson());
        product.UpdatedOnUtc = DateTime.UtcNow;
        await productService.UpdateProductAsync(product);
    }

    private async Task<CartJson> CartJsonAsync(Customer customer)
    {
        var store = await storeContext.GetCurrentStoreAsync();
        var lines = await shoppingCartService.GetShoppingCartAsync(customer, ShoppingCartType.ShoppingCart, store.Id);
        var priced = new List<(string Id, int ProductId, decimal UnitPrice, int Quantity, decimal Total)>();
        foreach (var line in lines.OrderBy(l => l.Id))
        {
            var (unitPrice, _, _) = await shoppingCartService.GetUnitPriceAsync(line, true);
            var (subTotal, _, _, _) = await shoppingCartService.GetSubTotalAsync(line, true);
            priced.Add((line.Id.ToString(), line.ProductId, unitPrice, line.Quantity, subTotal));
        }

        return await CartJsonAsync(customer.CustomerGuid.ToString(), priced);
    }

    private Task<CartJson> OrderCartJsonAsync(string id, IList<OrderItem> items) =>
        CartJsonAsync(id, [.. items.OrderBy(i => i.Id).Select(i => (i.Id.ToString(), i.ProductId, i.UnitPriceExclTax, i.Quantity, i.PriceExclTax))]);

    /// <summary>Cart JSON of priced lines; subtotal and total are the sum of the line totals (no tax, no shipping).</summary>
    private async Task<CartJson> CartJsonAsync(string id, IList<(string Id, int ProductId, decimal UnitPrice, int Quantity, decimal Total)> lines)
    {
        var products = (await productService.GetProductsByIdsAsync([.. lines.Select(l => l.ProductId).Distinct()])).Where(p => p is not null).ToList();
        var exported = (await exporter.ExportAsync(products)).Zip(products).ToDictionary(pair => pair.Second.Id, pair => pair.First);
        var currency = await exporter.CurrencyCodeAsync();

        var items = lines.Select(line =>
        {
            var product = exported.GetValueOrDefault(line.ProductId);
            return new CartItemJson(
                line.Id,
                product?.Sku,
                product?.Slug,
                product?.Title ?? string.Empty,
                product?.Image,
                ProductExporter.ToMoney(line.UnitPrice, currency),
                line.Quantity,
                ProductExporter.ToMoney(line.Total, currency),
                product?.Stock ?? 0);
        }).ToList();
        var total = ProductExporter.ToMoney(lines.Sum(l => l.Total), currency);
        return new CartJson(id, items, lines.Sum(l => l.Quantity), total, total);
    }

    private static DateTimeOffset Utc(DateTime utc) => new(DateTime.SpecifyKind(utc, DateTimeKind.Utc));

    private static string Sha256(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    [GeneratedRegex("^[A-Z]{2}\\z")]
    private static partial Regex CountryCode();
}
