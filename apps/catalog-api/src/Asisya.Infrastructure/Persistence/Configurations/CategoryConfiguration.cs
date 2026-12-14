using Asisya.Domain.Categories;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Asisya.Infrastructure.Persistence.Configurations;

internal sealed class CategoryConfiguration : IEntityTypeConfiguration<Category>
{
    public void Configure(EntityTypeBuilder<Category> builder)
    {
        builder.ToTable("categories", t => t.HasCheckConstraint(
            "ck_categories_picture_has_content_type",
            "(picture IS NULL) = (picture_content_type IS NULL)"));

        builder.HasKey(c => c.Id).HasName("pk_categories");
        builder.Property(c => c.Id).HasColumnName("category_id").UseIdentityAlwaysColumn();
        builder.Property(c => c.Name).HasColumnName("category_name").HasMaxLength(Category.NameMaxLength).IsRequired();
        builder.Property(c => c.Description).HasColumnName("description").HasMaxLength(Category.DescriptionMaxLength);
        builder.Property(c => c.Picture).HasColumnName("picture").HasColumnType("bytea");
        builder.Property(c => c.PictureContentType).HasColumnName("picture_content_type").HasMaxLength(50);
    }
}
