using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Asisya.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BulkGenerationJobsAndOutbox : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "bulk_generation_jobs",
                columns: table => new
                {
                    job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    requested_by_user_id = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    requested_count = table.Column<int>(type: "integer", nullable: false),
                    inserted_count = table.Column<long>(type: "bigint", nullable: false),
                    category_ids = table.Column<int[]>(type: "integer[]", nullable: false),
                    seed = table.Column<int>(type: "integer", nullable: false),
                    idempotency_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    request_fingerprint = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                    attempt_count = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    failure_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bulk_generation_jobs", x => x.job_id);
                    table.CheckConstraint("ck_bulk_generation_jobs_attempt_count_non_negative", "attempt_count >= 0");
                    table.CheckConstraint("ck_bulk_generation_jobs_category_ids_not_empty", "cardinality(category_ids) >= 1");
                    table.CheckConstraint("ck_bulk_generation_jobs_completed_at", "(status IN ('Completed', 'Failed')) = (completed_at IS NOT NULL)");
                    table.CheckConstraint("ck_bulk_generation_jobs_inserted_count", "(status = 'Completed' AND inserted_count = requested_count) OR (status <> 'Completed' AND inserted_count = 0)");
                    table.CheckConstraint("ck_bulk_generation_jobs_requested_count_positive", "requested_count > 0");
                    table.CheckConstraint("ck_bulk_generation_jobs_status", "status IN ('Pending', 'Processing', 'Retrying', 'Completed', 'Failed')");
                    table.ForeignKey(
                        name: "fk_bulk_generation_jobs_users_requested_by_user_id",
                        column: x => x.requested_by_user_id,
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "outbox_messages",
                columns: table => new
                {
                    message_id = table.Column<Guid>(type: "uuid", nullable: false),
                    message_type = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    payload = table.Column<string>(type: "jsonb", nullable: false),
                    correlation_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    next_attempt_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    dispatched_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    locked_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    attempt_count = table.Column<int>(type: "integer", nullable: false),
                    last_error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_outbox_messages", x => x.message_id);
                    table.CheckConstraint("ck_outbox_messages_attempt_count_non_negative", "attempt_count >= 0");
                });

            migrationBuilder.CreateIndex(
                name: "ix_bulk_generation_jobs_user_created_at",
                table: "bulk_generation_jobs",
                columns: new[] { "requested_by_user_id", "created_at", "job_id" },
                descending: new[] { false, true, true });

            migrationBuilder.CreateIndex(
                name: "ux_bulk_generation_jobs_user_idempotency_key",
                table: "bulk_generation_jobs",
                columns: new[] { "requested_by_user_id", "idempotency_key" },
                unique: true,
                filter: "idempotency_key IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_outbox_messages_dispatched_at",
                table: "outbox_messages",
                column: "dispatched_at",
                filter: "dispatched_at IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_outbox_messages_pending",
                table: "outbox_messages",
                column: "occurred_at",
                filter: "dispatched_at IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "bulk_generation_jobs");

            migrationBuilder.DropTable(
                name: "outbox_messages");
        }
    }
}
