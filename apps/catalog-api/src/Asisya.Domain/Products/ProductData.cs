namespace Asisya.Domain.Products;

public sealed record ProductData(
    string Name,
    int CategoryId,
    string? QuantityPerUnit,
    decimal UnitPrice,
    int UnitsInStock,
    int UnitsOnOrder,
    int ReorderLevel,
    bool Discontinued);
