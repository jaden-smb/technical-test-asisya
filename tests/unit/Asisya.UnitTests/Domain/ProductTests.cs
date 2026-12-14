using Asisya.Domain.Common;
using Asisya.Domain.Products;

namespace Asisya.UnitTests.Domain;

public sealed class ProductTests
{
    private static ProductData ValidData(decimal price = 199.99m) =>
        new("  Dell PowerEdge R760  ", 1, "1 unit", price, 10, 2, 5, false);

    [Fact]
    public void Create_trims_required_text()
    {
        var product = Product.Create(ValidData());

        Assert.Equal("Dell PowerEdge R760", product.Name);
    }

    [Theory]
    [InlineData(-0.01)]
    [InlineData(10.001)]
    public void Create_rejects_invalid_price(double price)
    {
        var ex = Assert.Throws<DomainException>(() => Product.Create(ValidData((decimal)price)));
        Assert.Equal(nameof(Product.UnitPrice), ex.PropertyName);
    }

    [Fact]
    public void Create_rejects_negative_inventory()
    {
        var data = ValidData() with { UnitsOnOrder = -1 };

        var ex = Assert.Throws<DomainException>(() => Product.Create(data));
        Assert.Equal(nameof(Product.UnitsOnOrder), ex.PropertyName);
    }

    [Fact]
    public void Create_rejects_blank_or_too_long_name()
    {
        Assert.Throws<DomainException>(() => Product.Create(ValidData() with { Name = "   " }));
        Assert.Throws<DomainException>(() => Product.Create(ValidData() with { Name = new string('x', Product.NameMaxLength + 1) }));
    }

    [Fact]
    public void Update_replaces_values_and_keeps_invariants()
    {
        var product = Product.Create(ValidData());

        product.Update(ValidData() with { Name = "Renamed", CategoryId = 2, UnitPrice = 5m, Discontinued = true });

        Assert.Equal("Renamed", product.Name);
        Assert.Equal(2, product.CategoryId);
        Assert.True(product.Discontinued);
        Assert.Throws<DomainException>(() => product.Update(ValidData() with { CategoryId = 0 }));
    }
}
