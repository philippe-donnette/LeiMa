using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LeiMa.Runner.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddRunTimesAndJobListIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "FinishedAt",
                table: "jobs",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "StartedAt",
                table: "jobs",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "FinishedAt",
                table: "job_tasks",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "StartedAt",
                table: "job_tasks",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_jobs_CreatedAt_Id",
                table: "jobs",
                columns: new[] { "CreatedAt", "Id" },
                descending: new bool[0]);

            migrationBuilder.CreateIndex(
                name: "IX_jobs_Status_CreatedAt",
                table: "jobs",
                columns: new[] { "Status", "CreatedAt" },
                descending: new[] { false, true });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_jobs_CreatedAt_Id",
                table: "jobs");

            migrationBuilder.DropIndex(
                name: "IX_jobs_Status_CreatedAt",
                table: "jobs");

            migrationBuilder.DropColumn(
                name: "FinishedAt",
                table: "jobs");

            migrationBuilder.DropColumn(
                name: "StartedAt",
                table: "jobs");

            migrationBuilder.DropColumn(
                name: "FinishedAt",
                table: "job_tasks");

            migrationBuilder.DropColumn(
                name: "StartedAt",
                table: "job_tasks");
        }
    }
}
