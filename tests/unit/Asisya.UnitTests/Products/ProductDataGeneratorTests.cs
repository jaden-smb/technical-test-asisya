using Asisya.Application.Categories;
using Asisya.Application.Products.BulkGeneration;
using Asisya.Domain.Products;

namespace Asisya.UnitTests.Products;

public sealed class ProductDataGeneratorTests
{
    private static readonly CategoryReference[] Categories = [new(1, "SERVIDORES"), new(2, "CLOUD")];

    [Fact]
    public void Same_seed_produces_identical_products()
    {
        var first = ProductDataGenerator.Generate(500, Categories, seed: 7).Select(Describe).ToList();
        var second = ProductDataGenerator.Generate(500, Categories, seed: 7).Select(Describe).ToList();
        var other = ProductDataGenerator.Generate(500, Categories, seed: 8).Select(Describe).ToList();

        Assert.Equal(first, second);
        Assert.NotEqual(first, other);
    }

    [Fact]
    public void Generated_products_respect_domain_limits_and_category_vocabulary()
    {
        var products = ProductDataGenerator.Generate(2_000, Categories, seed: 123).ToList();

        Assert.All(products, p =>
        {
            Assert.InRange(p.Name.Length, 1, Product.NameMaxLength);
            Assert.True(p.UnitPrice > 0);
            Assert.Equal(decimal.Round(p.UnitPrice, 2), p.UnitPrice);
            Assert.True(p.UnitsInStock >= 0 && p.UnitsOnOrder >= 0 && p.ReorderLevel >= 0);
            Assert.False(p.Discontinued && p.UnitsOnOrder > 0);
        });
        Assert.All(products.Where(p => p.CategoryId == 2), p => Assert.Contains("vCPU", p.Name, StringComparison.Ordinal));
        Assert.Contains(products, p => p.Discontinued);
    }

    private static ProductData Describe(Product p) =>
        new(p.Name, p.CategoryId, p.QuantityPerUnit, p.UnitPrice, p.UnitsInStock, p.UnitsOnOrder, p.ReorderLevel, p.Discontinued);
}
