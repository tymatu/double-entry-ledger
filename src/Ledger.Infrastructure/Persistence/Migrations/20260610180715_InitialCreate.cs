using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ledger.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "accounts",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    type = table.Column<short>(type: "smallint", nullable: false),
                    currency = table.Column<string>(type: "char(3)", fixedLength: true, nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_accounts", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "transactions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    idempotency_key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    request_hash = table.Column<string>(type: "char(64)", fixedLength: true, nullable: false),
                    status = table.Column<short>(type: "smallint", nullable: false),
                    source_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    destination_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    amount = table.Column<long>(type: "bigint", nullable: false),
                    currency = table.Column<string>(type: "char(3)", fixedLength: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    posted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    failure_reason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_transactions", x => x.id);
                    table.CheckConstraint("ck_transactions_amount_positive", "amount > 0");
                    table.CheckConstraint("ck_transactions_distinct_accounts", "source_account_id <> destination_account_id");
                    table.ForeignKey(
                        name: "FK_transactions_accounts_destination_account_id",
                        column: x => x.destination_account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_transactions_accounts_source_account_id",
                        column: x => x.source_account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "entries",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    transaction_id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    amount = table.Column<long>(type: "bigint", nullable: false),
                    currency = table.Column<string>(type: "char(3)", fixedLength: true, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_entries", x => x.id);
                    table.CheckConstraint("ck_entries_amount_nonzero", "amount <> 0");
                    table.ForeignKey(
                        name: "FK_entries_accounts_account_id",
                        column: x => x.account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_entries_transactions_transaction_id",
                        column: x => x.transaction_id,
                        principalTable: "transactions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ux_accounts_single_treasury_per_currency",
                table: "accounts",
                columns: new[] { "type", "currency" },
                unique: true,
                filter: "type = 1");

            migrationBuilder.CreateIndex(
                name: "ix_entries_account_id",
                table: "entries",
                column: "account_id");

            migrationBuilder.CreateIndex(
                name: "ix_entries_transaction_id",
                table: "entries",
                column: "transaction_id");

            migrationBuilder.CreateIndex(
                name: "IX_transactions_destination_account_id",
                table: "transactions",
                column: "destination_account_id");

            migrationBuilder.CreateIndex(
                name: "IX_transactions_source_account_id",
                table: "transactions",
                column: "source_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_transactions_status",
                table: "transactions",
                column: "status");

            migrationBuilder.CreateIndex(
                name: "ux_transactions_idempotency_key",
                table: "transactions",
                column: "idempotency_key",
                unique: true);

            // --- Domain invariants enforced in the database (not only in code) ---

            // 1) Entries are append-only: block UPDATE and DELETE.
            migrationBuilder.Sql(@"
                CREATE FUNCTION ledger_entries_block_mutation() RETURNS trigger AS $$
                BEGIN
                    RAISE EXCEPTION 'entries are append-only: % is not allowed', TG_OP;
                END;
                $$ LANGUAGE plpgsql;

                CREATE TRIGGER trg_entries_block_mutation
                    BEFORE UPDATE OR DELETE ON entries
                    FOR EACH ROW EXECUTE FUNCTION ledger_entries_block_mutation();");

            // 2) An entry's currency must match its account's currency.
            migrationBuilder.Sql(@"
                CREATE FUNCTION ledger_entries_currency_matches_account() RETURNS trigger AS $$
                DECLARE account_currency char(3);
                BEGIN
                    SELECT currency INTO account_currency FROM accounts WHERE id = NEW.account_id;
                    IF account_currency IS NULL THEN
                        RAISE EXCEPTION 'entry references unknown account %', NEW.account_id;
                    END IF;
                    IF account_currency <> NEW.currency THEN
                        RAISE EXCEPTION 'entry currency % does not match account currency %', NEW.currency, account_currency;
                    END IF;
                    RETURN NEW;
                END;
                $$ LANGUAGE plpgsql;

                CREATE TRIGGER trg_entries_currency_matches
                    BEFORE INSERT ON entries
                    FOR EACH ROW EXECUTE FUNCTION ledger_entries_currency_matches_account();");

            // 3) Entries of one transaction must sum to zero. Deferred to commit, when both sides are present.
            migrationBuilder.Sql(@"
                CREATE FUNCTION ledger_entries_balanced() RETURNS trigger AS $$
                DECLARE total bigint;
                BEGIN
                    SELECT COALESCE(SUM(amount), 0) INTO total FROM entries WHERE transaction_id = NEW.transaction_id;
                    IF total <> 0 THEN
                        RAISE EXCEPTION 'transaction % entries do not sum to zero (got %)', NEW.transaction_id, total;
                    END IF;
                    RETURN NULL;
                END;
                $$ LANGUAGE plpgsql;

                CREATE CONSTRAINT TRIGGER trg_entries_balanced
                    AFTER INSERT ON entries
                    DEFERRABLE INITIALLY DEFERRED
                    FOR EACH ROW EXECUTE FUNCTION ledger_entries_balanced();");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP FUNCTION IF EXISTS ledger_entries_balanced() CASCADE;");
            migrationBuilder.Sql("DROP FUNCTION IF EXISTS ledger_entries_currency_matches_account() CASCADE;");
            migrationBuilder.Sql("DROP FUNCTION IF EXISTS ledger_entries_block_mutation() CASCADE;");

            migrationBuilder.DropTable(
                name: "entries");

            migrationBuilder.DropTable(
                name: "transactions");

            migrationBuilder.DropTable(
                name: "accounts");
        }
    }
}
