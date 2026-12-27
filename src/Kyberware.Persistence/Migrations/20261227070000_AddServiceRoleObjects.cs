using Kyberware.Persistence.Sql;

using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kyberware.Persistence.Migrations;

/// <summary>
/// Creates what the control plane needs when its PostgreSQL role may not change the schema: the analytics tables, which
/// it created itself before, and the two functions for the partitions of the event tables.
/// </summary>
/// <remarks>
/// <para>
/// It also replaces the maintenance function that <c>InitialSchema</c> created. One event with an impossible time, or the
/// events of some weeks in the default partition, stopped that function forever, and a control plane that may not delete a
/// click could not repair this.
/// </para>
/// <para>
/// The model of EF Core has none of these objects, so the snapshot does not change. The rights of the roles are not here:
/// <see cref="Roles.ServiceRoles"/> sets them after each run of the migration bundle.
/// </para>
/// </remarks>
public partial class _20261227070000_AddServiceRoleObjects : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(KyberwareAnalyticsScripts.CreateAnalyticsTables);
        migrationBuilder.Sql(KyberwarePostgresScripts.CreateFallbackMaintenanceFunction);
        migrationBuilder.Sql(KyberwarePartitionScripts.CreatePartitionFunctions);
    }

    /// <inheritdoc />
    /// <remarks>
    /// The analytics tables stay. An earlier release creates them at its start, and they have the statistics of up to
    /// two years, also of days whose events are deleted. The maintenance function stays too: an earlier release calls it
    /// in the same way.
    /// </remarks>
    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql(KyberwarePartitionScripts.DropPartitionFunctions);
}
