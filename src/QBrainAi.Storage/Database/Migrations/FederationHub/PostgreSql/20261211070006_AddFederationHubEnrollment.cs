using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QBrainAi.Support.Mcp.Database.Migrations.FederationHub.PostgreSql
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
                    Key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    NodeId = table.Column<string>(type: "text", nullable: false),
                    ProjectId = table.Column<string>(type: "character varying(36)", maxLength: 36, nullable: false),
                    OwnerSubjectId = table.Column<string>(type: "text", nullable: false),
                    SchemaVersion = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FederationHubMemberships", x => x.Key);
                });

            migrationBuilder.CreateTable(
                name: "SyncSubscriptions",
                columns: table => new
                {
                    Key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    MembershipKey = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Branch = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    HubEpoch = table.Column<string>(type: "character varying(36)", maxLength: 36, nullable: false),
                    PublishedHead = table.Column<string>(type: "text", nullable: false),
                    PublishedGeneration = table.Column<long>(type: "bigint", nullable: false),
                    DesiredGeneration = table.Column<long>(type: "bigint", nullable: false),
                    SyncRequestedUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    NodeAcceptedHead = table.Column<string>(type: "text", nullable: true),
                    NodeReportedGeneration = table.Column<long>(type: "bigint", nullable: false),
                    Outcome = table.Column<string>(type: "text", nullable: true),
                    LastSeenUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    WorkerEpoch = table.Column<long>(type: "bigint", nullable: false),
                    ErrorCode = table.Column<string>(type: "text", nullable: true),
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
                });

            migrationBuilder.CreateTable(
                name: "FederationEnrollmentReceipts",
                columns: table => new
                {
                    Key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SubscriptionKey = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    RequestId = table.Column<string>(type: "character varying(36)", maxLength: 36, nullable: false)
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
                });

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
