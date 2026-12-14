using Asisya.Domain.Products;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Asisya.Infrastructure.Persistence.Configurations;

internal sealed class ProductConfiguration : IEntityTypeConfiguration<Product>
{
    public void Configure(EntityTypeBuilder<Product> builder)
    {
        builder.ToTable("products", t =>
        {
            t.HasCheckConstraint("ck_products_unit_price_non_negative", "unit_price >= 0");
            t.HasCheckConstraint("ck_products_units_in_stock_non_negative", "units_in_stock >= 0");
            t.HasCheckConstraint("ck_products_units_on_order_non_negative", "units_on_order >= 0");
            t.HasCheckConstraint("ck_products_reorder_level_non_negative", "reorder_level >= 0");
        });

        builder.HasKey(p => p.Id).HasName("pk_products");
        builder.Property(p => p.Id).HasColumnName("product_id").UseIdentityAlwaysColumn();
        builder.Property(p => p.Version).HasColumnName("xmin").IsRowVersion();
        builder.Property(p => p.Name).HasColumnName("product_name").HasMaxLength(Product.NameMaxLength).IsRequired();
        builder.Property(p => p.CategoryId).HasColumnName("category_id");
        builder.Property(p => p.QuantityPerUnit).HasColumnName("quantity_per_unit").HasMaxLength(Product.QuantityPerUnitMaxLength);
        builder.Property(p => p.UnitPrice).HasColumnName("unit_price").HasPrecision(12, Product.PriceScale).HasDefaultValue(0m);
        builder.Property(p => p.UnitsInStock).HasColumnName("units_in_stock").HasDefaultValue(0);
        builder.Property(p => p.UnitsOnOrder).HasColumnName("units_on_order").HasDefaultValue(0);
        builder.Property(p => p.ReorderLevel).HasColumnName("reorder_level").HasDefaultValue(0);
        builder.Property(p => p.Discontinued).HasColumnName("discontinued").HasDefaultValue(false);

        builder.HasOne(p => p.Category)
            .WithMany()
            .HasForeignKey(p => p.CategoryId)
            .HasConstraintName("fk_products_categories_category_id")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(p => new { p.CategoryId, p.UnitPrice }, "ix_products_category_id_unit_price");
        builder.HasIndex(p => p.UnitPrice, "ix_products_unit_price");
        builder.HasIndex(p => p.Name, "ix_products_product_name");
        builder.HasIndex(p => p.Name, "ix_products_product_name_trgm")
            .HasMethod("gin")
            .HasOperators("gin_trgm_ops");
    }
}
