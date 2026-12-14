using Asisya.Application.Categories;
using Asisya.Domain.Products;

namespace Asisya.Application.Products.BulkGeneration;

internal static class ProductDataGenerator
{
    private static readonly string[] ServerModels =
    [
        "Dell PowerEdge R660", "Dell PowerEdge R760", "HPE ProLiant DL360 Gen11", "HPE ProLiant DL380 Gen11",
        "Lenovo ThinkSystem SR650 V3", "Lenovo ThinkSystem SR630 V3", "Cisco UCS C240 M7", "Supermicro SYS-621C",
        "Fujitsu PRIMERGY RX2540 M7", "Inspur NF5280M7",
    ];

    private static readonly string[] Processors =
        ["Xeon Silver 4410Y", "Xeon Gold 5418Y", "Xeon Gold 6430", "Xeon Platinum 8462Y", "EPYC 9124", "EPYC 9354"];

    private static readonly int[] MemoryGb = [32, 64, 128, 256, 512, 1024];

    private static readonly string[] StorageOptions =
        ["2x 960GB SSD", "4x 1.92TB SSD", "8x 2.4TB SAS", "2x 3.84TB NVMe", "12x 8TB HDD"];

    private static readonly string[] CloudProviders =
        ["AWS", "Azure", "Google Cloud", "Oracle Cloud", "IBM Cloud", "DigitalOcean"];

    private static readonly string[] CloudServices =
    [
        "Compute Instance", "Managed Kubernetes", "Object Storage", "Managed PostgreSQL", "Load Balancer",
        "CDN Distribution", "Backup Vault", "Serverless Functions", "Private Network Link", "WAF Policy",
    ];

    private static readonly string[] CloudTiers = ["Basic", "Standard", "Premium", "Enterprise"];

    private static readonly string[] CloudTerms = ["1 month", "3 months", "12 months", "36 months"];

    private static readonly string[] GenericAdjectives = ["Compact", "Advanced", "Industrial", "Smart", "Modular", "Pro"];

    private static readonly string[] GenericNouns = ["Controller", "Module", "Appliance", "Kit", "Adapter", "Unit"];

    private enum Profile
    {
        Servers,
        Cloud,
        Generic,
    }

    public static IEnumerable<Product> Generate(int count, IReadOnlyList<CategoryReference> categories, int seed)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfZero(categories.Count);

        return GenerateIterator(count, categories, seed);
    }

    private static IEnumerable<Product> GenerateIterator(int count, IReadOnlyList<CategoryReference> categories, int seed)
    {
        var random = new Random(seed);
        var profiles = categories.Select(c => ProfileFor(c.CategoryName)).ToArray();

        for (var i = 0; i < count; i++)
        {
            var slot = i % categories.Count;
            yield return profiles[slot] switch
            {
                Profile.Servers => Server(random, categories[slot].CategoryId),
                Profile.Cloud => Cloud(random, categories[slot].CategoryId),
                _ => Generic(random, categories[slot].CategoryId),
            };
        }
    }

    private static Profile ProfileFor(string categoryName) =>
        categoryName.Contains("SERVIDOR", StringComparison.OrdinalIgnoreCase)
        || categoryName.Contains("SERVER", StringComparison.OrdinalIgnoreCase)
            ? Profile.Servers
            : categoryName.Contains("CLOUD", StringComparison.OrdinalIgnoreCase)
                ? Profile.Cloud
                : Profile.Generic;

    private static Product Server(Random random, int categoryId)
    {
        var memory = Pick(random, MemoryGb);
        var name = $"{Pick(random, ServerModels)} {Pick(random, Processors)} {memory}GB {Pick(random, StorageOptions)}";
        var price = Price(random, 1_800m + (memory * 9m), 6_000m + (memory * 30m));
        return Build(random, name, categoryId, "1 unit", price, maxStock: 120);
    }

    private static Product Cloud(Random random, int categoryId)
    {
        var tier = random.Next(CloudTiers.Length);
        var name = $"{Pick(random, CloudProviders)} {Pick(random, CloudServices)} {CloudTiers[tier]} {1 << random.Next(1, 7)} vCPU";
        var price = Price(random, 25m * (tier + 1), 900m * (tier + 1));
        return Build(random, name, categoryId, $"{Pick(random, CloudTerms)} subscription", price, maxStock: 10_000);
    }

    private static Product Generic(Random random, int categoryId)
    {
        var name = $"{Pick(random, GenericAdjectives)} {Pick(random, GenericNouns)} {random.Next(100, 9999)}";
        return Build(random, name, categoryId, $"{random.Next(1, 25)} units per box", Price(random, 5m, 750m), maxStock: 1_000);
    }

    private static Product Build(Random random, string name, int categoryId, string quantityPerUnit, decimal price, int maxStock)
    {
        var discontinued = random.Next(100) < 5;
        return Product.Create(new ProductData(
            name,
            categoryId,
            quantityPerUnit,
            price,
            UnitsInStock: random.Next(0, maxStock + 1),
            UnitsOnOrder: discontinued ? 0 : random.Next(0, (maxStock / 4) + 1),
            ReorderLevel: random.Next(0, 11) * 5,
            Discontinued: discontinued));
    }

    private static decimal Price(Random random, decimal min, decimal max) =>
        decimal.Round(min + ((max - min) * (decimal)random.NextDouble()), Product.PriceScale);

    private static T Pick<T>(Random random, T[] values) => values[random.Next(values.Length)];
}
