using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Asisya.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class IndexBulkGenerationRecovery : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_bulk_generation_jobs_active_recovery",
                table: "bulk_generation_jobs",
                columns: new[] { "updated_at", "job_id" },
                filter: "NOT (status IN ('Completed', 'Failed'))");

            // EF's index metadata cannot describe a PostgreSQL expression index.
            migrationBuilder.Sql("""
                CREATE INDEX ix_outbox_messages_pending_job_id
                    ON outbox_messages ((payload->>'jobId'))
                    WHERE dispatched_at IS NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_outbox_messages_pending_job_id",
                table: "outbox_messages");

            migrationBuilder.DropIndex(
                name: "ix_bulk_generation_jobs_active_recovery",
                table: "bulk_generation_jobs");
        }
    }
}
