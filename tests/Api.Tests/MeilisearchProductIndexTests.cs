using Api.Commerce;
using Api.Commerce.Meilisearch;

namespace Api.Tests;

public sealed class MeilisearchProductIndexTests
{
    [Fact]
    public void A_price_cap_filters_on_price_in_invariant_culture()
    {
        Assert.Null(MeilisearchProductIndex.Filter(new ProductFilters()));
        Assert.Equal("price <= 99.5", MeilisearchProductIndex.Filter(new ProductFilters(MaxPrice: 99.5m)));
        Assert.EndsWith(" AND price <= 1000", MeilisearchProductIndex.Filter(new ProductFilters(Category: "Laptops", MaxPrice: 1000m)));
    }
}
