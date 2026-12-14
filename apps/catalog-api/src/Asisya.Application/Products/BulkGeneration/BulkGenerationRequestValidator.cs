using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Asisya.Application.Abstractions;
using Asisya.Application.Categories;
using Asisya.Application.Common;
using Asisya.Domain.Products;

namespace Asisya.Application.Products.BulkGeneration;

internal static class BulkGenerationRequestValidator
{
    public const string IdempotencyKeyField = "idempotencyKey";

    public static (int Count, int[] CategoryIds) Validate(GenerateProductsRequest request, BulkGenerationOptions options)
    {
        var errors = new ValidationErrors();
        var categoryIds = request.CategoryIds?.Distinct().ToArray() ?? [];
        AddLimitErrors(errors, request.Count, categoryIds, options);
        errors.ThrowIfAny();
        return (request.Count!.Value, categoryIds);
    }

    public static void ValidateLimits(int count, int[] categoryIds, BulkGenerationOptions options)
    {
        var errors = new ValidationErrors();
        AddLimitErrors(errors, count, categoryIds, options);
        errors.ThrowIfAny();
    }

    public static void ValidateIdempotencyKey(string? idempotencyKey)
    {
        if (idempotencyKey is null)
        {
            return;
        }

        var errors = new ValidationErrors();
        errors.AddIf(idempotencyKey.Length is 0 or > BulkGenerationJob.IdempotencyKeyMaxLength
                || idempotencyKey.Any(c => c is < '!' or > '~'),
            IdempotencyKeyField,
            $"Idempotency-Key must be 1 to {BulkGenerationJob.IdempotencyKeyMaxLength} printable ASCII characters without spaces.");
        errors.ThrowIfAny();
    }

    public static async Task<CategoryReference[]> ResolveCategoriesAsync(
        ICategoryRepository categories, IReadOnlyCollection<int> categoryIds, CancellationToken cancellationToken)
    {
        var references = await categories.GetReferencesAsync(categoryIds, cancellationToken);
        var missing = categoryIds.Except(references.Select(r => r.CategoryId)).ToArray();
        if (missing.Length > 0)
        {
            throw new RequestValidationException(new Dictionary<string, string[]>
            {
                ["categoryIds"] = [$"Categories not found: {string.Join(", ", missing)}."],
            });
        }

        return [.. categoryIds.Select(id => references.First(r => r.CategoryId == id))];
    }

    public static string Fingerprint(int count, IReadOnlyList<int> categoryIds, int? seed)
    {
        var canonical = string.Create(CultureInfo.InvariantCulture,
            $"v1|count={count}|categoryIds={string.Join(',', categoryIds)}|seed={(seed is { } value ? value.ToString(CultureInfo.InvariantCulture) : "random")}");
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    private static void AddLimitErrors(ValidationErrors errors, int? count, int[] categoryIds, BulkGenerationOptions options) =>
        errors.AddIf(count is null, "count", "Count is required.")
              .AddIf(count is < 1 || count > options.MaxProductsPerRequest, "count",
                  $"Count must be between 1 and {options.MaxProductsPerRequest}.")
              .AddIf(categoryIds.Length == 0, "categoryIds", "At least one category id is required.")
              .AddIf(categoryIds.Length > options.MaxCategoriesPerRequest, "categoryIds",
                  $"At most {options.MaxCategoriesPerRequest} categories are allowed.")
              .AddIf(categoryIds.Any(id => id <= 0), "categoryIds", "Category ids must be positive integers.");
}
