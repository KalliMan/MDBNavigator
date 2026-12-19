using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MDBNavigator.Connections.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddConnectionEncryption : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "encryption_mode",
                table: "saved_connections",
                type: "TEXT",
                maxLength: 16,
                nullable: false,
                defaultValue: "Prefer");

            migrationBuilder.AddColumn<string>(
                name: "host_name_in_certificate",
                table: "saved_connections",
                type: "TEXT",
                maxLength: 253,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "trust_server_certificate",
                table: "saved_connections",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);

            // AddColumn gave every row PostgreSQL's default.
            migrationBuilder.Sql("UPDATE saved_connections SET encryption_mode = 'Mandatory' WHERE server_type = 'MSSQLServer';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "encryption_mode",
                table: "saved_connections");

            migrationBuilder.DropColumn(
                name: "host_name_in_certificate",
                table: "saved_connections");

            migrationBuilder.DropColumn(
                name: "trust_server_certificate",
                table: "saved_connections");
        }
    }
}
