using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MyVideoGameList.Server.Data.Migrations
{
    /// <summary>The mark on the site's own lists (ADR 0118): false for every list there is, all of them a member's.</summary>
    /// <remarks>
    /// A constant default, so adding the column rewrites nothing, and the revision still serving while this runs
    /// goes on inserting lists without naming it.
    /// </remarks>
    public partial class CuratedLists : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsCurated",
                table: "CustomLists",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "IsCurated",
                table: "CustomLists");
        }
    }
}
