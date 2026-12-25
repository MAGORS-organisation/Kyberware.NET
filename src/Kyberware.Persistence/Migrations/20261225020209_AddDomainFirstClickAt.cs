using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kyberware.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261225020209_AddDomainFirstClickAt : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "first_click_at",
            table: "domains",
            type: "timestamp with time zone",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "first_click_at",
            table: "domains");

        // The rollup worker keeps a watermark for the marks. If it stayed, the next upgrade would look only at the
        // clicks after it. The table belongs to the analytics module and can be absent.
        migrationBuilder.Sql(
            """
            DO $kyberware_fn$
            BEGIN
                IF to_regclass('analytics_rollup_state') IS NOT NULL THEN
                    DELETE FROM analytics_rollup_state WHERE name = 'domain_first_click';
                END IF;
            END;
            $kyberware_fn$;
            """);
    }
}
