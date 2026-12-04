using System;
using His.Hope.Persistence.Tenancy.Rls;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CommerceService.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Buyer companies, their address book and members (docs/architecture/nacoms-manufacturing/11-cong-ty-buyer.vi.md),
    /// with tenant RLS policies (policies only, as in AddTenantRlsPolicies).
    /// </summary>
    public partial class AddBuyerOrganizations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "commerce_buyer_addresses",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantKey = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Label = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Recipient = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Phone = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Line = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    Ward = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Province = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    IsDefault = table.Column<bool>(type: "boolean", nullable: false),
                    Active = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_commerce_buyer_addresses", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "commerce_buyer_members",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantKey = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Role = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    SpendingLimit = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    JoinedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    RemovedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_commerce_buyer_members", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "commerce_buyer_organizations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantKey = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Code = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    LegalName = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    TaxCode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    PriceTier = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    PaymentTerms = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    CreditLimit = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    Currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    ApprovalThreshold = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    SecondApprovalThreshold = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    ErpCustomerCode = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_commerce_buyer_organizations", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_commerce_buyer_addresses_TenantKey_OrganizationId_Kind",
                table: "commerce_buyer_addresses",
                columns: new[] { "TenantKey", "OrganizationId", "Kind" });

            migrationBuilder.CreateIndex(
                name: "IX_commerce_buyer_members_TenantKey_OrganizationId_UserId",
                table: "commerce_buyer_members",
                columns: new[] { "TenantKey", "OrganizationId", "UserId" },
                unique: true,
                filter: "\"Status\" <> 'removed'");

            migrationBuilder.CreateIndex(
                name: "IX_commerce_buyer_members_TenantKey_UserId",
                table: "commerce_buyer_members",
                columns: new[] { "TenantKey", "UserId" });

            migrationBuilder.CreateIndex(
                name: "IX_commerce_buyer_organizations_TenantKey_Code",
                table: "commerce_buyer_organizations",
                columns: new[] { "TenantKey", "Code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_commerce_buyer_organizations_TenantKey_Status",
                table: "commerce_buyer_organizations",
                columns: new[] { "TenantKey", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_commerce_buyer_organizations_TenantKey_TaxCode",
                table: "commerce_buyer_organizations",
                columns: new[] { "TenantKey", "TaxCode" },
                unique: true,
                filter: "\"TaxCode\" <> ''");

            migrationBuilder.EnableTenantRls("commerce_buyer_organizations", tenantColumn: "TenantKey", enforcement: TenantRlsEnforcement.PoliciesOnly);
            migrationBuilder.EnableTenantRls("commerce_buyer_addresses", tenantColumn: "TenantKey", enforcement: TenantRlsEnforcement.PoliciesOnly);
            migrationBuilder.EnableTenantRls("commerce_buyer_members", tenantColumn: "TenantKey", enforcement: TenantRlsEnforcement.PoliciesOnly);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DisableTenantRls("commerce_buyer_organizations");
            migrationBuilder.DisableTenantRls("commerce_buyer_addresses");
            migrationBuilder.DisableTenantRls("commerce_buyer_members");

            migrationBuilder.DropTable(
                name: "commerce_buyer_addresses");

            migrationBuilder.DropTable(
                name: "commerce_buyer_members");

            migrationBuilder.DropTable(
                name: "commerce_buyer_organizations");
        }
    }
}
