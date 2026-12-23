using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Element.Services.Element.Infrastructure.Persistence.Migrations;

/// <summary>
/// The database states the rules the code already keeps: a history point has a positive price, and neither the stock
/// copy nor the market depth is negative. It also gives the ticker's volume an index; the query read every trade
/// ever made, on every ticker of every anonymous visitor.
/// Hand-written, idempotent SQL. The constraints are NOT VALID, so rows written before them are not checked, but any
/// later write to such a row is, and the price simulator writes every element every 15 seconds. Broken copies are
/// therefore set to zero first; the next read of inventory-service's shelf brings the real figures.
/// </summary>
[DbContext(typeof(ElementDbContext))]
[Migration("20261223000000_PriceAndStockRules")]
public partial class PriceAndStockRules : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            -- ALTER TABLE waits for everybody who is reading the table, and every later reader waits behind it: behind
            -- a backup or a long report the tickers of the older replicas would stand still. Give up after two seconds;
            -- the start tries again every two seconds and gets its turn when the long reader is done.
            SET LOCAL lock_timeout = '2s';

            CREATE INDEX IF NOT EXISTS "IX_StockReservations_lower_ElementSymbol_CreatedAt"
                ON "StockReservations" (lower("ElementSymbol"), "CreatedAt");

            UPDATE "ChemicalElements"
            SET "StockWeightGrams" = greatest("StockWeightGrams", 0),
                "ReservedWeightGrams" = greatest("ReservedWeightGrams", 0),
                "StockVersion" = greatest("StockVersion", 0),
                "MarketDepthGrams" = greatest("MarketDepthGrams", 0)
            WHERE "StockWeightGrams" < 0 OR "ReservedWeightGrams" < 0 OR "StockVersion" < 0 OR "MarketDepthGrams" < 0;

            DO $$
            BEGIN
                IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'CK_ChemicalElements_StockCopy_NotNegative') THEN
                    ALTER TABLE "ChemicalElements" ADD CONSTRAINT "CK_ChemicalElements_StockCopy_NotNegative"
                        CHECK ("StockWeightGrams" >= 0 AND "ReservedWeightGrams" >= 0 AND "StockVersion" >= 0) NOT VALID;
                END IF;
                IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'CK_ChemicalElements_MarketDepthGrams_NotNegative') THEN
                    ALTER TABLE "ChemicalElements" ADD CONSTRAINT "CK_ChemicalElements_MarketDepthGrams_NotNegative"
                        CHECK ("MarketDepthGrams" >= 0) NOT VALID;
                END IF;
                IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'CK_PriceHistories_Price_Positive') THEN
                    ALTER TABLE "PriceHistories" ADD CONSTRAINT "CK_PriceHistories_Price_Positive"
                        CHECK ("Price" > 0) NOT VALID;
                END IF;
            END $$;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE "PriceHistories" DROP CONSTRAINT IF EXISTS "CK_PriceHistories_Price_Positive";
            ALTER TABLE "ChemicalElements" DROP CONSTRAINT IF EXISTS "CK_ChemicalElements_MarketDepthGrams_NotNegative";
            ALTER TABLE "ChemicalElements" DROP CONSTRAINT IF EXISTS "CK_ChemicalElements_StockCopy_NotNegative";
            DROP INDEX IF EXISTS "IX_StockReservations_lower_ElementSymbol_CreatedAt";
            """);
    }
}
