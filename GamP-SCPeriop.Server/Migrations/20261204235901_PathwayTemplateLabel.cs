using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GamP_SCPeriop.Server.Migrations
{
    /// <inheritdoc />
    public partial class PathwayTemplateLabel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "PathwayTemplateId",
                table: "Pathways",
                type: "int",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Pathways_PathwayTemplateId",
                table: "Pathways",
                column: "PathwayTemplateId");

            migrationBuilder.AddForeignKey(
                name: "FK_Pathways_PathwayTemplates_PathwayTemplateId",
                table: "Pathways",
                column: "PathwayTemplateId",
                principalTable: "PathwayTemplates",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Pathways_PathwayTemplates_PathwayTemplateId",
                table: "Pathways");

            migrationBuilder.DropIndex(
                name: "IX_Pathways_PathwayTemplateId",
                table: "Pathways");

            migrationBuilder.DropColumn(
                name: "PathwayTemplateId",
                table: "Pathways");
        }
    }
}
