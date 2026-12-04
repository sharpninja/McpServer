using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QBrainAi.Support.Mcp.Storage.DoltMigrations.Migrations
{
    /// <summary>Adds the workspace session history index to the Dolt standalone schema.</summary>
    /// <remarks>2026-12-04: FR-MCP-186 ac-DoltBaselineAndUpgrade, TR-MCP-FEDERATION-013, TEST-MCP-234.
    /// This provider-owned migration preserves all existing columns and rows.</remarks>
    public partial class Schema2 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Dolt can commit index DDL before EF records the migration. Startup verifies a
            // pre-existing index's definition and then safely retries the same migration.
            migrationBuilder.Sql("""
                CREATE INDEX IF NOT EXISTS `IX_SessionLogs_WorkspaceId_LastUpdated`
                ON `SessionLogs` (`WorkspaceId`, `LastUpdated`)
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_SessionLogs_WorkspaceId_LastUpdated",
                table: "SessionLogs");
        }
    }
}
