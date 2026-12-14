using Asisya.Domain.Categories;
using Asisya.Domain.Common;

namespace Asisya.Domain.Products;

public sealed class Product
{
    public const int NameMaxLength = 100;
    public const int QuantityPerUnitMaxLength = 50;
    public const int PriceScale = 2;
    public const decimal MaxUnitPrice = 9_999_999_999.99m;

    private Product()
    {
        Name = string.Empty;
    }

    public int Id { get; private set; }

    public uint Version { get; private set; }

    public string Name { get; private set; }

    public int CategoryId { get; private set; }

    public Category? Category { get; private set; }

    public string? QuantityPerUnit { get; private set; }

    public decimal UnitPrice { get; private set; }

    public int UnitsInStock { get; private set; }

    public int UnitsOnOrder { get; private set; }

    public int ReorderLevel { get; private set; }

    public bool Discontinued { get; private set; }

    public static Product Create(ProductData data)
    {
        var product = new Product();
        product.Apply(data);
        return product;
    }

    public void Update(ProductData data) => Apply(data);

    private void Apply(ProductData data)
    {
        if (data.CategoryId <= 0)
        {
            throw new DomainException(nameof(CategoryId), "CategoryId must reference an existing category.");
        }

        Name = Guard.RequiredText(data.Name, NameMaxLength, nameof(Name));
        CategoryId = data.CategoryId;
        QuantityPerUnit = Guard.OptionalText(data.QuantityPerUnit, QuantityPerUnitMaxLength, nameof(QuantityPerUnit));
        UnitPrice = ValidatePrice(data.UnitPrice);
        UnitsInStock = Guard.NonNegative(data.UnitsInStock, nameof(UnitsInStock));
        UnitsOnOrder = Guard.NonNegative(data.UnitsOnOrder, nameof(UnitsOnOrder));
        ReorderLevel = Guard.NonNegative(data.ReorderLevel, nameof(ReorderLevel));
        Discontinued = data.Discontinued;
    }

    private static decimal ValidatePrice(decimal price)
    {
        if (price < 0)
        {
            throw new DomainException(nameof(UnitPrice), "UnitPrice cannot be negative.");
        }

        if (price > MaxUnitPrice)
        {
            throw new DomainException(nameof(UnitPrice), $"UnitPrice cannot exceed {MaxUnitPrice}.");
        }

        if (decimal.Round(price, PriceScale) != price)
        {
            throw new DomainException(nameof(UnitPrice), $"UnitPrice supports at most {PriceScale} decimal places.");
        }

        return price;
    }
}
