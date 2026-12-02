using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CommerceService.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCommerceProductMedia : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Category",
                table: "commerce_products",
                type: "character varying(100)",
                maxLength: 100,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string[]>(
                name: "GalleryImageUrls",
                table: "commerce_products",
                type: "text[]",
                nullable: false,
                defaultValue: new string[0]);

            migrationBuilder.AddColumn<string>(
                name: "ImageUrl",
                table: "commerce_products",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<bool>(
                name: "IsActive",
                table: "commerce_products",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "PackSize",
                table: "commerce_products",
                type: "character varying(100)",
                maxLength: 100,
                nullable: false,
                defaultValue: "");

            // Backfill the pilot catalog rows (seeded before these columns existed) with the
            // category, pack size and image the buyer app previously hard-coded per SKU.
            migrationBuilder.Sql(@"
UPDATE commerce_products AS p
SET ""Category"" = v.category, ""PackSize"" = v.pack_size, ""ImageUrl"" = v.image_url
FROM (VALUES
                ('11111111-1111-1111-1111-111111111101'::uuid, 'xoai', 'Túi 100g', 'https://images.unsplash.com/photo-1605027990126-548a374fe831?auto=format&fit=crop&w=900&q=80'),
                ('11111111-1111-1111-1111-111111111102'::uuid, 'xoai', 'Túi 100g', 'https://images.unsplash.com/photo-1559181563-c2780ebf9d4d?auto=format&fit=crop&w=900&q=80'),
                ('11111111-1111-1111-1111-111111111103'::uuid, 'thom', 'Túi 100g', 'https://images.unsplash.com/photo-1587049350793-b760d7b16036?auto=format&fit=crop&w=900&q=80'),
                ('11111111-1111-1111-1111-111111111104'::uuid, 'thom', 'Túi 100g', 'https://images.unsplash.com/photo-1550258989-632a7033001a?auto=format&fit=crop&w=900&q=80'),
                ('11111111-1111-1111-1111-111111111105'::uuid, 'chanh-day', '', 'https://images.unsplash.com/photo-1615485290624-6c1f5a1a2ae4?auto=format&fit=crop&w=900&q=80'),
                ('11111111-1111-1111-1111-111111111106'::uuid, 'mix', '', 'https://images.unsplash.com/photo-1610837125200-a876848f7aeb?auto=format&fit=crop&w=900&q=80'),
                ('11111111-1111-1111-1111-111111111107'::uuid, 'tac', '', 'https://images.unsplash.com/photo-1587735246450-1d7d43f7f9b7?auto=format&fit=crop&w=900&q=80'),
                ('11111111-1111-1111-1111-111111111108'::uuid, 'chom', '', 'https://images.unsplash.com/photo-1595475203575-5d2716c8c6c3?auto=format&fit=crop&w=900&q=80')
) AS v(id, category, pack_size, image_url)
WHERE p.""Id"" = v.id AND p.""ImageUrl"" = '';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Category",
                table: "commerce_products");

            migrationBuilder.DropColumn(
                name: "GalleryImageUrls",
                table: "commerce_products");

            migrationBuilder.DropColumn(
                name: "ImageUrl",
                table: "commerce_products");

            migrationBuilder.DropColumn(
                name: "IsActive",
                table: "commerce_products");

            migrationBuilder.DropColumn(
                name: "PackSize",
                table: "commerce_products");
        }
    }
}
