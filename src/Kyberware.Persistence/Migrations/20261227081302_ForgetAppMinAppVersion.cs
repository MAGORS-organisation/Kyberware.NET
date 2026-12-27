using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kyberware.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261227081302_ForgetAppMinAppVersion : Migration
{
    // Nothing reads or writes apps.min_app_version anymore, so the model does not have it. This migration is empty, because
    // the column stays for one more release: the migration job of the Helm chart runs while the pods of 1.0.0-a3 still
    // answer, and 1.0.0-a3 selects the column. A later release drops it, with a lock timeout, because each lookup of a short
    // link that is not in a cache reads this table.

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}
