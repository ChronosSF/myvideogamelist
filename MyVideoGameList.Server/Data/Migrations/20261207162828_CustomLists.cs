using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace MyVideoGameList.Server.Data.Migrations
{
    /// <summary>
    /// A member's own lists of games, and the list as a third thing a reader can report (ADR 0117).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Two new tables, which the revision still serving while this runs never reads or writes, and one
    /// column on <c>ContentReports</c> that it never names: its inserts leave the column null, and the
    /// rewritten check, "exactly one of three", holds them as the old "one of two" did. So the release can
    /// migrate under the old revision and roll back past it.
    /// </para>
    /// <para>
    /// Under the migration task's five-second lock timeout (ADR 0079): the column is nullable with no
    /// default, so adding it rewrites nothing, and the check reads a table an admin keeps near empty. A
    /// release refused with <c>55P03</c> is re-run.
    /// </para>
    /// </remarks>
    public partial class CustomLists : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_ContentReports_OneSubject",
                table: "ContentReports");

            migrationBuilder.AddColumn<int>(
                name: "CustomListId",
                table: "ContentReports",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "CustomLists",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    UserId = table.Column<string>(type: "text", nullable: false),
                    PublicId = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    Name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    Description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Visibility = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, defaultValue: "private"),
                    IsRanked = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    PublishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    HiddenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CustomLists", x => x.Id);
                    table.UniqueConstraint("AK_CustomLists_Id_UserId", x => new { x.Id, x.UserId });
                    table.CheckConstraint("CK_CustomLists_PublicId", "\"PublicId\" ~ '^[0123456789bcdfghjkmnpqrstvwxyz]{12}$'");
                    table.CheckConstraint("CK_CustomLists_Published", "\"Visibility\" <> 'public' OR \"PublishedAt\" IS NOT NULL");
                    table.CheckConstraint("CK_CustomLists_Visibility", "\"Visibility\" IN ('public', 'private')");
                    table.ForeignKey(
                        name: "FK_CustomLists_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CustomListItems",
                columns: table => new
                {
                    CustomListId = table.Column<int>(type: "integer", nullable: false),
                    GameId = table.Column<int>(type: "integer", nullable: false),
                    UserId = table.Column<string>(type: "text", nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: true),
                    Note = table.Column<string>(type: "character varying(280)", maxLength: 280, nullable: true),
                    AddedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CustomListItems", x => new { x.CustomListId, x.GameId });
                    table.CheckConstraint("CK_CustomListItems_Position_Range", "\"Position\" IS NULL OR (\"Position\" >= -1000000000 AND \"Position\" <= 1000000000)");
                    table.ForeignKey(
                        name: "FK_CustomListItems_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_CustomListItems_CustomLists_CustomListId_UserId",
                        columns: x => new { x.CustomListId, x.UserId },
                        principalTable: "CustomLists",
                        principalColumns: new[] { "Id", "UserId" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ContentReports_CustomListId",
                table: "ContentReports",
                column: "CustomListId");

            migrationBuilder.CreateIndex(
                name: "IX_ContentReports_UserId_CustomListId",
                table: "ContentReports",
                columns: new[] { "UserId", "CustomListId" },
                unique: true,
                filter: "\"CustomListId\" IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ContentReports_OneSubject",
                table: "ContentReports",
                sql: "num_nonnulls(\"ReviewId\", \"ProfileUserId\", \"CustomListId\") = 1");

            migrationBuilder.CreateIndex(
                name: "IX_CustomListItems_CustomListId_UserId",
                table: "CustomListItems",
                columns: new[] { "CustomListId", "UserId" });

            migrationBuilder.CreateIndex(
                name: "IX_CustomListItems_GameId",
                table: "CustomListItems",
                column: "GameId");

            migrationBuilder.CreateIndex(
                name: "IX_CustomListItems_UserId",
                table: "CustomListItems",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_CustomLists_HiddenAt",
                table: "CustomLists",
                column: "HiddenAt",
                filter: "\"HiddenAt\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_CustomLists_PublicId",
                table: "CustomLists",
                column: "PublicId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CustomLists_UserId_CreatedAt",
                table: "CustomLists",
                columns: new[] { "UserId", "CreatedAt" });

            migrationBuilder.AddForeignKey(
                name: "FK_ContentReports_CustomLists_CustomListId",
                table: "ContentReports",
                column: "CustomListId",
                principalTable: "CustomLists",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ContentReports_CustomLists_CustomListId",
                table: "ContentReports");

            migrationBuilder.DropTable(
                name: "CustomListItems");

            migrationBuilder.DropTable(
                name: "CustomLists");

            migrationBuilder.DropIndex(
                name: "IX_ContentReports_CustomListId",
                table: "ContentReports");

            migrationBuilder.DropIndex(
                name: "IX_ContentReports_UserId_CustomListId",
                table: "ContentReports");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ContentReports_OneSubject",
                table: "ContentReports");

            migrationBuilder.DropColumn(
                name: "CustomListId",
                table: "ContentReports");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ContentReports_OneSubject",
                table: "ContentReports",
                sql: "(\"ReviewId\" IS NULL) <> (\"ProfileUserId\" IS NULL)");
        }
    }
}
