using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QBrainAi.Support.Mcp.Database.Migrations.FederationHub.PostgreSql
{
    /// <inheritdoc />
    public partial class AddFederationHubPublications : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PendingPublicationKey",
                table: "FederationHubPublishedBranches",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "FederationHubPublications",
                columns: table => new
                {
                    Key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    BranchKey = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    NodeId = table.Column<string>(type: "text", nullable: false),
                    RequestId = table.Column<string>(type: "character varying(36)", maxLength: 36, nullable: false),
                    HubEpoch = table.Column<string>(type: "character varying(36)", maxLength: 36, nullable: false),
                    CandidateHead = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ExpectedHead = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ReceiptId = table.Column<string>(type: "character varying(36)", maxLength: 36, nullable: false),
                    Generation = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FederationHubPublications", x => x.Key);
                    table.ForeignKey(
                        name: "FK_FedPublication_Branch",
                        column: x => x.BranchKey,
                        principalTable: "FederationHubPublishedBranches",
                        principalColumn: "Key",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_FederationHubPublications_BranchKey",
                table: "FederationHubPublications",
                column: "BranchKey");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FederationHubPublications");

            migrationBuilder.DropColumn(
                name: "PendingPublicationKey",
                table: "FederationHubPublishedBranches");
        }
    }
}
