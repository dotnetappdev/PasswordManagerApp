using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VaultGuard.DAL.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class AddSharedVaults : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SharedVaults",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    VaultId = table.Column<int>(type: "int", nullable: false),
                    OwnerId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    OwnerEmail = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    VaultName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    OwnerKey = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SharedVaults", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SharedVaultItems",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    SharedVaultId = table.Column<int>(type: "int", nullable: false),
                    SourceItemId = table.Column<int>(type: "int", nullable: false),
                    Payload = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Pending = table.Column<bool>(type: "bit", nullable: false),
                    PendingDelete = table.Column<bool>(type: "bit", nullable: false),
                    ChangedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SharedVaultItems", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SharedVaultItems_SharedVaults_SharedVaultId",
                        column: x => x.SharedVaultId,
                        principalTable: "SharedVaults",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SharedVaultMembers",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    SharedVaultId = table.Column<int>(type: "int", nullable: false),
                    UserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    Email = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    CanEdit = table.Column<bool>(type: "bit", nullable: false),
                    WrappedKey = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    KeyId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    AddedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SharedVaultMembers", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SharedVaultMembers_SharedVaults_SharedVaultId",
                        column: x => x.SharedVaultId,
                        principalTable: "SharedVaults",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SharedVaultItems_SharedVaultId",
                table: "SharedVaultItems",
                column: "SharedVaultId");

            migrationBuilder.CreateIndex(
                name: "IX_SharedVaultItems_SourceItemId",
                table: "SharedVaultItems",
                column: "SourceItemId");

            migrationBuilder.CreateIndex(
                name: "IX_SharedVaultMembers_SharedVaultId",
                table: "SharedVaultMembers",
                column: "SharedVaultId");

            migrationBuilder.CreateIndex(
                name: "IX_SharedVaultMembers_UserId",
                table: "SharedVaultMembers",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_SharedVaults_OwnerId",
                table: "SharedVaults",
                column: "OwnerId");

            migrationBuilder.CreateIndex(
                name: "IX_SharedVaults_VaultId",
                table: "SharedVaults",
                column: "VaultId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SharedVaultItems");

            migrationBuilder.DropTable(
                name: "SharedVaultMembers");

            migrationBuilder.DropTable(
                name: "SharedVaults");
        }
    }
}
