using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QBrainAi.Support.Mcp.Database.Migrations.FederationHub.Dolt
{
    /// <summary>Creates the unversioned Federation hub enrollment and subscription tables.</summary>
    /// <remarks>2026-12-11: FR-MCP-176 ac-DifferentHostPathsSameProject, FR-MCP-179 ac-PollReadDoesNotAcknowledge,
    /// TR-MCP-FEDERATION-003/006 and TEST-MCP-224/227.</remarks>
    public partial class AddFederationHubEnrollment : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "FederationHubMemberships",
                columns: table => new
                {
                    Key = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    NodeId = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ProjectId = table.Column<string>(type: "varchar(36)", maxLength: 36, nullable: false, collation: "utf8mb4_0900_bin")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    OwnerSubjectId = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    SchemaVersion = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin")
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FederationHubMemberships", x => x.Key);
                })
                .Annotation("MySql:CharSet", "utf8mb4")
                .Annotation("Relational:Collation", "utf8mb4_0900_bin");

            migrationBuilder.CreateTable(
                name: "SyncSubscriptions",
                columns: table => new
                {
                    Key = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    MembershipKey = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Branch = table.Column<string>(type: "varchar(120)", maxLength: 120, nullable: false, collation: "utf8mb4_0900_bin")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    HubEpoch = table.Column<string>(type: "varchar(36)", maxLength: 36, nullable: false, collation: "utf8mb4_0900_bin")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    PublishedHead = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_0900_bin")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    PublishedGeneration = table.Column<long>(type: "bigint", nullable: false),
                    DesiredGeneration = table.Column<long>(type: "bigint", nullable: false),
                    SyncRequestedUtc = table.Column<string>(type: "varchar(33)", nullable: false, collation: "utf8mb4_0900_bin")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    NodeAcceptedHead = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_bin")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    NodeReportedGeneration = table.Column<long>(type: "bigint", nullable: false),
                    Outcome = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_bin")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    LastSeenUtc = table.Column<string>(type: "varchar(33)", nullable: true, collation: "utf8mb4_0900_bin")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    WorkerEpoch = table.Column<long>(type: "bigint", nullable: false),
                    ErrorCode = table.Column<string>(type: "longtext", nullable: true, collation: "utf8mb4_0900_bin")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Revision = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SyncSubscriptions", x => x.Key);
                    table.ForeignKey(
                        name: "FK_SyncSubscription_Membership",
                        column: x => x.MembershipKey,
                        principalTable: "FederationHubMemberships",
                        principalColumn: "Key",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4")
                .Annotation("Relational:Collation", "utf8mb4_0900_bin");

            migrationBuilder.CreateTable(
                name: "FederationEnrollmentReceipts",
                columns: table => new
                {
                    Key = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    SubscriptionKey = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin")
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    RequestId = table.Column<string>(type: "varchar(36)", maxLength: 36, nullable: false, collation: "utf8mb4_0900_bin")
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FederationEnrollmentReceipts", x => x.Key);
                    table.ForeignKey(
                        name: "FK_FedEnrollmentReceipt_Subscription",
                        column: x => x.SubscriptionKey,
                        principalTable: "SyncSubscriptions",
                        principalColumn: "Key",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4")
                .Annotation("Relational:Collation", "utf8mb4_0900_bin");

            migrationBuilder.CreateIndex(
                name: "IX_FederationEnrollmentReceipts_SubscriptionKey",
                table: "FederationEnrollmentReceipts",
                column: "SubscriptionKey");

            migrationBuilder.CreateIndex(
                name: "IX_FederationHubMemberships_ProjectId",
                table: "FederationHubMemberships",
                column: "ProjectId");

            migrationBuilder.CreateIndex(
                name: "IX_SyncSubscriptions_MembershipKey",
                table: "SyncSubscriptions",
                column: "MembershipKey");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FederationEnrollmentReceipts");

            migrationBuilder.DropTable(
                name: "SyncSubscriptions");

            migrationBuilder.DropTable(
                name: "FederationHubMemberships");
        }
    }
}
