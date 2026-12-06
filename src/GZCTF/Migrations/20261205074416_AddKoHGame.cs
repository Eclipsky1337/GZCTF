using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace GZCTF.Migrations
{
    /// <inheritdoc />
    public partial class AddKoHGame : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "KoHGameStates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ChallengeId = table.Column<int>(type: "integer", nullable: false),
                    ResultType = table.Column<byte>(type: "smallint", nullable: false),
                    Settlement = table.Column<byte>(type: "smallint", nullable: false),
                    HighPoints = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    LowPoints = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    Decay = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    RankLimit = table.Column<int>(type: "integer", nullable: true),
                    ConfigVersion = table.Column<int>(type: "integer", nullable: false),
                    ReporterTokenHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ProtectedReporterToken = table.Column<string>(type: "text", nullable: false),
                    ReporterUpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ReporterRevokedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ContainerId = table.Column<Guid>(type: "uuid", nullable: true),
                    SpecHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ResourcesCleanupAfter = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ResourcesDeletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KoHGameStates", x => x.Id);
                    table.ForeignKey(
                        name: "FK_KoHGameStates_Containers_ContainerId",
                        column: x => x.ContainerId,
                        principalTable: "Containers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_KoHGameStates_GameChallenges_ChallengeId",
                        column: x => x.ChallengeId,
                        principalTable: "GameChallenges",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "KoHTestSessions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ChallengeId = table.Column<int>(type: "integer", nullable: false),
                    ResultType = table.Column<byte>(type: "smallint", nullable: false),
                    Settlement = table.Column<byte>(type: "smallint", nullable: false),
                    ReporterTokenHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ProtectedReporterToken = table.Column<string>(type: "text", nullable: false),
                    ContainerId = table.Column<Guid>(type: "uuid", nullable: true),
                    SpecHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ClosedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ResourcesDeletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KoHTestSessions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_KoHTestSessions_Containers_ContainerId",
                        column: x => x.ContainerId,
                        principalTable: "Containers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_KoHTestSessions_GameChallenges_ChallengeId",
                        column: x => x.ChallengeId,
                        principalTable: "GameChallenges",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "KoHUnits",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    SessionId = table.Column<Guid>(type: "uuid", nullable: false),
                    IsTest = table.Column<bool>(type: "boolean", nullable: false),
                    ChallengeId = table.Column<int>(type: "integer", nullable: false),
                    RoundId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Sequence = table.Column<int>(type: "integer", nullable: false),
                    FirstAcceptedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LastAcceptedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KoHUnits", x => x.Id);
                    table.ForeignKey(
                        name: "FK_KoHUnits_GameChallenges_ChallengeId",
                        column: x => x.ChallengeId,
                        principalTable: "GameChallenges",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "KoHTestTeams",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    SessionId = table.Column<Guid>(type: "uuid", nullable: false),
                    SyntheticParticipationId = table.Column<int>(type: "integer", nullable: false),
                    TeamName = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    TokenHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ProtectedToken = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KoHTestTeams", x => x.Id);
                    table.ForeignKey(
                        name: "FK_KoHTestTeams_KoHTestSessions_SessionId",
                        column: x => x.SessionId,
                        principalTable: "KoHTestSessions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "KoHReports",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    SessionId = table.Column<Guid>(type: "uuid", nullable: false),
                    IsTest = table.Column<bool>(type: "boolean", nullable: false),
                    ChallengeId = table.Column<int>(type: "integer", nullable: false),
                    UnitId = table.Column<long>(type: "bigint", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    ResultType = table.Column<byte>(type: "smallint", nullable: false),
                    Settlement = table.Column<byte>(type: "smallint", nullable: false),
                    RawResultsJson = table.Column<string>(type: "text", nullable: false),
                    ContentHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    AcceptedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KoHReports", x => x.Id);
                    table.ForeignKey(
                        name: "FK_KoHReports_GameChallenges_ChallengeId",
                        column: x => x.ChallengeId,
                        principalTable: "GameChallenges",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_KoHReports_KoHUnits_UnitId",
                        column: x => x.UnitId,
                        principalTable: "KoHUnits",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_KoHGameStates_ChallengeId",
                table: "KoHGameStates",
                column: "ChallengeId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_KoHGameStates_ContainerId",
                table: "KoHGameStates",
                column: "ContainerId");

            migrationBuilder.CreateIndex(
                name: "IX_KoHGameStates_ReporterTokenHash",
                table: "KoHGameStates",
                column: "ReporterTokenHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_KoHReports_ChallengeId_IsTest_AcceptedAt",
                table: "KoHReports",
                columns: new[] { "ChallengeId", "IsTest", "AcceptedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_KoHReports_SessionId_UnitId_Revision",
                table: "KoHReports",
                columns: new[] { "SessionId", "UnitId", "Revision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_KoHReports_UnitId",
                table: "KoHReports",
                column: "UnitId");

            migrationBuilder.CreateIndex(
                name: "IX_KoHTestSessions_ChallengeId",
                table: "KoHTestSessions",
                column: "ChallengeId");

            migrationBuilder.CreateIndex(
                name: "IX_KoHTestSessions_ContainerId",
                table: "KoHTestSessions",
                column: "ContainerId");

            migrationBuilder.CreateIndex(
                name: "IX_KoHTestSessions_ReporterTokenHash",
                table: "KoHTestSessions",
                column: "ReporterTokenHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_KoHTestTeams_SessionId_SyntheticParticipationId",
                table: "KoHTestTeams",
                columns: new[] { "SessionId", "SyntheticParticipationId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_KoHTestTeams_TokenHash",
                table: "KoHTestTeams",
                column: "TokenHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_KoHUnits_ChallengeId_IsTest",
                table: "KoHUnits",
                columns: new[] { "ChallengeId", "IsTest" });

            migrationBuilder.CreateIndex(
                name: "IX_KoHUnits_SessionId_RoundId",
                table: "KoHUnits",
                columns: new[] { "SessionId", "RoundId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_KoHUnits_SessionId_Sequence",
                table: "KoHUnits",
                columns: new[] { "SessionId", "Sequence" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "KoHGameStates");

            migrationBuilder.DropTable(
                name: "KoHReports");

            migrationBuilder.DropTable(
                name: "KoHTestTeams");

            migrationBuilder.DropTable(
                name: "KoHUnits");

            migrationBuilder.DropTable(
                name: "KoHTestSessions");
        }
    }
}
