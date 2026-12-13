using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GnollHackServer.Data.Migrations;

/// <inheritdoc />
public partial class _20261213151248_AddSystemAiConfigKeyHint : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "KeyHint",
            table: "SystemAiApiConfigurations",
            type: "nvarchar(8)",
            maxLength: 8,
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "KeyHint",
            table: "SystemAiApiConfigurations");
    }
}
