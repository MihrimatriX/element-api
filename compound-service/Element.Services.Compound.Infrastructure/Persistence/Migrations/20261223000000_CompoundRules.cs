using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Element.Services.Compound.Infrastructure.Persistence.Migrations;

/// <summary>
/// The database states the rules the seeder keeps, because rows can also be added by hand: a price is calculated with
/// GramsPerUnit and PriceMult, so neither may be zero or negative, and there are three kinds of product.
/// Hand-written, idempotent SQL; NOT VALID, so rows that are already there are left alone and cannot stop the start.
/// </summary>
[DbContext(typeof(CompoundDbContext))]
[Migration("20261223000000_CompoundRules")]
public partial class CompoundRules : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            -- ALTER TABLE waits for everybody who is reading the table, and every later reader waits behind it. Give
            -- up after two seconds, so that older replicas can read on; the start tries again every two seconds and
            -- gets its turn when the long reader, a backup for example, is done.
            SET LOCAL lock_timeout = '2s';

            DO $$
            BEGIN
                IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'CK_Compounds_PriceFactors_Positive') THEN
                    ALTER TABLE "Compounds" ADD CONSTRAINT "CK_Compounds_PriceFactors_Positive"
                        CHECK ("GramsPerUnit" > 0 AND "PriceMult" > 0) NOT VALID;
                END IF;
                IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'CK_Compounds_Kind') THEN
                    ALTER TABLE "Compounds" ADD CONSTRAINT "CK_Compounds_Kind"
                        CHECK ("Kind" IN ('allotrope', 'compound', 'preparation')) NOT VALID;
                END IF;
            END $$;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE "Compounds" DROP CONSTRAINT IF EXISTS "CK_Compounds_Kind";
            ALTER TABLE "Compounds" DROP CONSTRAINT IF EXISTS "CK_Compounds_PriceFactors_Positive";
            """);
    }
}
