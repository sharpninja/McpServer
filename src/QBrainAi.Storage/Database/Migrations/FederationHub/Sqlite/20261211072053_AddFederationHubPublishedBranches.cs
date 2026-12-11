using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QBrainAi.Support.Mcp.Database.Migrations.FederationHub.Sqlite
{
    /// <inheritdoc />
    public partial class AddFederationHubPublishedBranches : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "FederationHubEpoch",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false),
                    Value = table.Column<string>(type: "TEXT", maxLength: 36, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FederationHubEpoch", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "FederationHubPublishedBranches",
                columns: table => new
                {
                    Key = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    ProjectId = table.Column<string>(type: "TEXT", maxLength: 36, nullable: false),
                    Branch = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    Head = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    Generation = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FederationHubPublishedBranches", x => x.Key);
                });

            migrationBuilder.CreateIndex(
                name: "IX_FederationHubPublishedBranches_ProjectId",
                table: "FederationHubPublishedBranches",
                column: "ProjectId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FederationHubEpoch");

            migrationBuilder.DropTable(
                name: "FederationHubPublishedBranches");
        }
    }
}
