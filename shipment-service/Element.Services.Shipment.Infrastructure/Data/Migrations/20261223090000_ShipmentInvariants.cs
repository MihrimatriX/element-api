using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Element.Services.Shipment.Infrastructure.Data.Migrations;

/// <summary>
/// The table repeats the rules of the domain: a shipment has grams, a shipped one has a tracking number and a
/// dispatch time and a failed one has neither, and no two shipments share a tracking number. Safe on a database
/// that is in use: the constraints are NOT VALID (rows from before are not checked), and the index becomes unique
/// only when the table holds no number twice. Otherwise it stays as it was and the log says so.
/// </summary>
[DbContext(typeof(ShipmentDbContext))]
[Migration("20261223090000_ShipmentInvariants")]
public partial class ShipmentInvariants : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // ALTER TABLE waits for everybody who is reading the table, and every later reader waits behind it. Give up
        // after two seconds; the start tries again and gets its turn when the long reader is done.
        migrationBuilder.Sql("SET LOCAL lock_timeout = '2s';");

        migrationBuilder.Sql("""
            DO $$
            BEGIN
                IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'CK_Shipments_QuantityPositive') THEN
                    ALTER TABLE "Shipments" ADD CONSTRAINT "CK_Shipments_QuantityPositive"
                        CHECK ("Quantity" > 0) NOT VALID;
                END IF;
                IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'CK_Shipments_OutcomeComplete') THEN
                    ALTER TABLE "Shipments" ADD CONSTRAINT "CK_Shipments_OutcomeComplete"
                        CHECK (("Status" = 'Shipped') = ("TrackingNumber" IS NOT NULL)
                           AND ("Status" = 'Shipped') = ("DispatchedAt" IS NOT NULL)) NOT VALID;
                END IF;

                IF EXISTS (SELECT 1 FROM "Shipments" WHERE "TrackingNumber" IS NOT NULL
                           GROUP BY "TrackingNumber" HAVING count(*) > 1) THEN
                    RAISE WARNING 'Shipments holds a tracking number twice; IX_Shipments_TrackingNumber stays non-unique.';
                ELSE
                    DROP INDEX IF EXISTS "IX_Shipments_TrackingNumber";
                    CREATE UNIQUE INDEX "IX_Shipments_TrackingNumber" ON "Shipments" ("TrackingNumber");
                END IF;
            END $$;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP INDEX IF EXISTS "IX_Shipments_TrackingNumber";
            CREATE INDEX "IX_Shipments_TrackingNumber" ON "Shipments" ("TrackingNumber");
            ALTER TABLE "Shipments" DROP CONSTRAINT IF EXISTS "CK_Shipments_OutcomeComplete";
            ALTER TABLE "Shipments" DROP CONSTRAINT IF EXISTS "CK_Shipments_QuantityPositive";
            """);
    }
}
