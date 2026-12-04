using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GamP_SCPeriop.Server.Migrations
{
    /// <inheritdoc />
    public partial class ModuleProposals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ParameterProposals");

            migrationBuilder.AddColumn<int>(
                name: "CreatedById",
                table: "ModuleComponents",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "OriginalComponentId",
                table: "ModuleComponents",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ModuleProposals",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    EnrollmentId = table.Column<int>(type: "int", nullable: false),
                    ModuleId = table.Column<int>(type: "int", nullable: false),
                    ModuleTitle = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ProposedById = table.Column<int>(type: "int", nullable: false),
                    ProposerRole = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    SnapshotJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    TeacherNote = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    DecisionNote = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    DecidedById = table.Column<int>(type: "int", nullable: true),
                    DecidedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ModuleProposals", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ModuleProposals_Enrollments_EnrollmentId",
                        column: x => x.EnrollmentId,
                        principalTable: "Enrollments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ModuleProposals_Users_DecidedById",
                        column: x => x.DecidedById,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ModuleProposals_Users_ProposedById",
                        column: x => x.ProposedById,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ModuleProposals_DecidedById",
                table: "ModuleProposals",
                column: "DecidedById");

            migrationBuilder.CreateIndex(
                name: "IX_ModuleProposals_EnrollmentId",
                table: "ModuleProposals",
                column: "EnrollmentId");

            migrationBuilder.CreateIndex(
                name: "IX_ModuleProposals_ProposedById",
                table: "ModuleProposals",
                column: "ProposedById");

            migrationBuilder.CreateIndex(
                name: "IX_ModuleProposals_Status",
                table: "ModuleProposals",
                column: "Status");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ModuleProposals");

            migrationBuilder.DropColumn(
                name: "CreatedById",
                table: "ModuleComponents");

            migrationBuilder.DropColumn(
                name: "OriginalComponentId",
                table: "ModuleComponents");

            migrationBuilder.CreateTable(
                name: "ParameterProposals",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    EnrollmentId = table.Column<int>(type: "int", nullable: false),
                    AddedComponentTemplateId = table.Column<int>(type: "int", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    DecidedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    DecidedById = table.Column<int>(type: "int", nullable: true),
                    DecisionNote = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    ModuleId = table.Column<int>(type: "int", nullable: false),
                    ProposedById = table.Column<int>(type: "int", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    Stage = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    TeacherNote = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    Title = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ParameterProposals", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ParameterProposals_Enrollments_EnrollmentId",
                        column: x => x.EnrollmentId,
                        principalTable: "Enrollments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ParameterProposals_Users_DecidedById",
                        column: x => x.DecidedById,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ParameterProposals_Users_ProposedById",
                        column: x => x.ProposedById,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ParameterProposals_DecidedById",
                table: "ParameterProposals",
                column: "DecidedById");

            migrationBuilder.CreateIndex(
                name: "IX_ParameterProposals_EnrollmentId",
                table: "ParameterProposals",
                column: "EnrollmentId");

            migrationBuilder.CreateIndex(
                name: "IX_ParameterProposals_ProposedById",
                table: "ParameterProposals",
                column: "ProposedById");

            migrationBuilder.CreateIndex(
                name: "IX_ParameterProposals_Status",
                table: "ParameterProposals",
                column: "Status");
        }
    }
}
