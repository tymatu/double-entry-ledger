using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ledger.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTransactionStatusGuard : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Enforce the transaction lifecycle in the database, independent of the app's concurrency token.
            // Terminal states (Posted = 1, Failed = 2) never change again, and a Posted transaction's financial
            // fields are frozen — so a manual UPDATE cannot rewrite a posted transaction or revive a terminal one.
            migrationBuilder.Sql(@"
                CREATE FUNCTION ledger_transactions_guard_update() RETURNS trigger AS $$
                BEGIN
                    IF OLD.status IN (1, 2) AND NEW.status IS DISTINCT FROM OLD.status THEN
                        RAISE EXCEPTION 'transaction % is terminal (status %); status cannot change to %',
                            OLD.id, OLD.status, NEW.status;
                    END IF;

                    IF OLD.status = 1 AND (
                           NEW.amount IS DISTINCT FROM OLD.amount
                        OR NEW.currency IS DISTINCT FROM OLD.currency
                        OR NEW.source_account_id IS DISTINCT FROM OLD.source_account_id
                        OR NEW.destination_account_id IS DISTINCT FROM OLD.destination_account_id
                    ) THEN
                        RAISE EXCEPTION 'transaction % is posted; its financial fields are immutable', OLD.id;
                    END IF;

                    RETURN NEW;
                END;
                $$ LANGUAGE plpgsql;

                CREATE TRIGGER trg_transactions_guard_update
                    BEFORE UPDATE ON transactions
                    FOR EACH ROW EXECUTE FUNCTION ledger_transactions_guard_update();");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP FUNCTION IF EXISTS ledger_transactions_guard_update() CASCADE;");
        }
    }
}
