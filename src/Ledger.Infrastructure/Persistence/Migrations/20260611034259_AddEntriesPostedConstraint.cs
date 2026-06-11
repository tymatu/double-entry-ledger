using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ledger.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddEntriesPostedConstraint : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Entries may only belong to a Posted (= 1) transaction. Deferred to commit so the posting transaction
            // (status = Posted + entries together) passes, while attaching entries to a Pending/Failed one is rejected.
            migrationBuilder.Sql(@"
                CREATE FUNCTION ledger_entries_only_for_posted() RETURNS trigger AS $$
                DECLARE tx_status smallint;
                BEGIN
                    SELECT status INTO tx_status FROM transactions WHERE id = NEW.transaction_id;
                    IF tx_status IS DISTINCT FROM 1 THEN
                        RAISE EXCEPTION 'entry % belongs to transaction % whose status is % (only Posted may have entries)',
                            NEW.id, NEW.transaction_id, tx_status;
                    END IF;
                    RETURN NULL;
                END;
                $$ LANGUAGE plpgsql;

                CREATE CONSTRAINT TRIGGER trg_entries_only_for_posted
                    AFTER INSERT ON entries
                    DEFERRABLE INITIALLY DEFERRED
                    FOR EACH ROW EXECUTE FUNCTION ledger_entries_only_for_posted();");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP FUNCTION IF EXISTS ledger_entries_only_for_posted() CASCADE;");
        }
    }
}
