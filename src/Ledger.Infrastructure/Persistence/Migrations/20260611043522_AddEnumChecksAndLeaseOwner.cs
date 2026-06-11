using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ledger.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddEnumChecksAndLeaseOwner : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "locked_by",
                table: "outbox_messages",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_transactions_status",
                table: "transactions",
                sql: "status IN (0, 1, 2)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_accounts_type",
                table: "accounts",
                sql: "type IN (0, 1)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_transactions_status",
                table: "transactions");

            migrationBuilder.DropCheckConstraint(
                name: "ck_accounts_type",
                table: "accounts");

            migrationBuilder.DropColumn(
                name: "locked_by",
                table: "outbox_messages");
        }
    }
}
