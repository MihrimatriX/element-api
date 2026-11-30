using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Element.Services.Element.Infrastructure.Persistence.Migrations;

/// <summary>
/// The stock columns of ChemicalElements become a copy of inventory-service's shelf (review finding 5).
/// StockVersion is the version of the inventory row the copy came from. MarketDepthGrams takes over the role
/// the stock had in the price model: it starts as the stock each element has at this moment, so prices move
/// exactly as before once the stock columns are overwritten with inventory's figures.
/// Hand-written, idempotent SQL: the scaffold wanted 119 UpdateData calls with the seeded stock, which would
/// not match a database whose stock had already moved. Running it again leaves an existing depth alone.
/// </summary>
[DbContext(typeof(ElementDbContext))]
[Migration("20261130092654_InventoryStockCopy")]
public partial class InventoryStockCopy : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE "ChemicalElements" ADD COLUMN IF NOT EXISTS "MarketDepthGrams" numeric(18,4) NOT NULL DEFAULT 0;
            ALTER TABLE "ChemicalElements" ADD COLUMN IF NOT EXISTS "StockVersion" bigint NOT NULL DEFAULT 0;
            UPDATE "ChemicalElements" SET "MarketDepthGrams" = "StockWeightGrams" WHERE "MarketDepthGrams" = 0;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE "ChemicalElements" DROP COLUMN IF EXISTS "MarketDepthGrams";
            ALTER TABLE "ChemicalElements" DROP COLUMN IF EXISTS "StockVersion";
            """);
    }
}
