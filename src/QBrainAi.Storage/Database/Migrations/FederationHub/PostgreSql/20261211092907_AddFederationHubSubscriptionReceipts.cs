using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QBrainAi.Support.Mcp.Database.Migrations.FederationHub.PostgreSql
{
    /// <inheritdoc />
    public partial class AddFederationHubSubscriptionReceipts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "FederationSyncOperations",
                columns: table => new
                {
                    Key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SubscriptionKey = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ReceiptId = table.Column<string>(type: "character varying(36)", maxLength: 36, nullable: false),
                    RequestId = table.Column<string>(type: "character varying(36)", maxLength: 36, nullable: false),
                    HubEpoch = table.Column<string>(type: "character varying(36)", maxLength: 36, nullable: false),
                    WorkerEpoch = table.Column<long>(type: "bigint", nullable: false),
                    IsClaim = table.Column<bool>(type: "boolean", nullable: false),
                    Generation = table.Column<long>(type: "bigint", nullable: true),
                    Head = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Outcome = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FederationSyncOperations", x => x.Key);
                    table.ForeignKey(
                        name: "FK_FedSyncOperation_Subscription",
                        column: x => x.SubscriptionKey,
                        principalTable: "SyncSubscriptions",
                        principalColumn: "Key",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "FederationSyncTargets",
                columns: table => new
                {
                    Key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SubscriptionKey = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Head = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FederationSyncTargets", x => x.Key);
                    table.ForeignKey(
                        name: "FK_FedSyncTarget_Subscription",
                        column: x => x.SubscriptionKey,
                        principalTable: "SyncSubscriptions",
                        principalColumn: "Key",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_FederationSyncOperations_SubscriptionKey",
                table: "FederationSyncOperations",
                column: "SubscriptionKey");

            migrationBuilder.CreateIndex(
                name: "IX_FederationSyncTargets_SubscriptionKey",
                table: "FederationSyncTargets",
                column: "SubscriptionKey");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FederationSyncOperations");

            migrationBuilder.DropTable(
                name: "FederationSyncTargets");
        }
    }
}
