using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kyberware.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261228172357_ForgetInstallLoginKeyHash : Migration
{
    // Nothing reads or writes installs.login_key_hash anymore, so the model has neither the column nor its index. This
    // migration is empty, because both stay in the database for one more release. The migration job of the Helm chart runs
    // while the pods of 1.0.0-a3 still answer, and they read and write the column. The values that they stored stay too,
    // because an update of a large table would hold back some requests of the SDKs. A later release drops the column with a
    // lock timeout, because /v1/resolve and /v1/events read this table. It also removes installs.login_key_hash from the
    // manifest of the archive.

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}
