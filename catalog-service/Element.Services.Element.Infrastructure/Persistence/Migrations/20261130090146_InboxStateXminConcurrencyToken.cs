using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Element.Services.Element.Infrastructure.Persistence.Migrations;

/// <summary>
/// Model-only migration: InboxState gets PostgreSQL's xmin system column as its concurrency token (see
/// ElementDbContext.OnModelCreating). xmin exists on every row already, so there is no DDL to run and nothing
/// to undo; this migration only brings the model snapshot in step, which is what Migrate() compares against.
/// </summary>
[DbContext(typeof(ElementDbContext))]
[Migration("20261130090146_InboxStateXminConcurrencyToken")]
public partial class InboxStateXminConcurrencyToken : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}
