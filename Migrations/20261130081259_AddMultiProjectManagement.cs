using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WorkFlow.Mvc.Migrations
{
    /// <inheritdoc />
    public partial class AddMultiProjectManagement : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Tasks_CodeNumber",
                table: "Tasks");

            migrationBuilder.AddColumn<string>(
                name: "AssigneeId",
                table: "Tasks",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ProjectId",
                table: "Tasks",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TaskCodePrefix",
                table: "Tasks",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Projects",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    Code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    TaskCodePrefix = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Color = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: false),
                    Icon = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    OwnerId = table.Column<string>(type: "text", nullable: true),
                    IsArchived = table.Column<bool>(type: "boolean", nullable: false),
                    IsDefault = table.Column<bool>(type: "boolean", nullable: false),
                    NextTaskNumber = table.Column<long>(type: "bigint", nullable: false),
                    CreatedDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Projects", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Projects_AspNetUsers_OwnerId",
                        column: x => x.OwnerId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ProjectMembers",
                columns: table => new
                {
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<string>(type: "text", nullable: false),
                    Role = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProjectMembers", x => new { x.ProjectId, x.UserId });
                    table.ForeignKey(
                        name: "FK_ProjectMembers_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ProjectMembers_Projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "Projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.Sql("""
                INSERT INTO "Projects"
                    ("Id", "Name", "Description", "Code", "TaskCodePrefix", "Color", "Icon", "OwnerId",
                     "IsArchived", "IsDefault", "NextTaskNumber", "CreatedDate")
                SELECT gen_random_uuid(), 'Görevlerim', '', 'WFDEFAULT' || upper(substr(md5("Id"), 1, 20)),
                       'WF', '#7864D9', 'folder', "Id", false, true, 1, CURRENT_TIMESTAMP
                FROM "AspNetUsers";

                INSERT INTO "Projects"
                    ("Id", "Name", "Description", "Code", "TaskCodePrefix", "Color", "Icon", "OwnerId",
                     "IsArchived", "IsDefault", "NextTaskNumber", "CreatedDate")
                SELECT gen_random_uuid(), 'Sahipsiz eski görevler', '', 'WFLEGACY', 'WF', '#7864D9', 'folder',
                       NULL, true, true, 1, CURRENT_TIMESTAMP
                WHERE EXISTS (SELECT 1 FROM "Tasks" WHERE "OwnerId" IS NULL);

                UPDATE "Tasks" AS task
                SET "ProjectId" = project."Id", "TaskCodePrefix" = 'WF'
                FROM "Projects" AS project
                WHERE project."IsDefault" AND task."OwnerId" IS NOT DISTINCT FROM project."OwnerId";

                INSERT INTO "ProjectMembers" ("ProjectId", "UserId", "Role")
                SELECT "Id", "OwnerId", 0 FROM "Projects" WHERE "OwnerId" IS NOT NULL;
                """);

            migrationBuilder.AlterColumn<Guid>(
                name: "ProjectId", table: "Tasks", type: "uuid", nullable: false,
                oldClrType: typeof(Guid), oldType: "uuid", oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "TaskCodePrefix", table: "Tasks", type: "character varying(32)", maxLength: 32, nullable: false,
                oldClrType: typeof(string), oldType: "character varying(32)", oldMaxLength: 32, oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Tasks_AssigneeId",
                table: "Tasks",
                column: "AssigneeId");

            migrationBuilder.CreateIndex(
                name: "IX_Tasks_ProjectId_CodeNumber",
                table: "Tasks",
                columns: new[] { "ProjectId", "CodeNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Tasks_TaskCodePrefix_CodeNumber",
                table: "Tasks",
                columns: new[] { "TaskCodePrefix", "CodeNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ProjectMembers_UserId",
                table: "ProjectMembers",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_Projects_Code",
                table: "Projects",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Projects_OwnerId",
                table: "Projects",
                column: "OwnerId",
                unique: true,
                filter: "\"IsDefault\" AND \"OwnerId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Projects_TaskCodePrefix",
                table: "Projects",
                column: "TaskCodePrefix",
                unique: true,
                filter: "NOT \"IsDefault\"");

            migrationBuilder.AddForeignKey(
                name: "FK_Tasks_AspNetUsers_AssigneeId",
                table: "Tasks",
                column: "AssigneeId",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Tasks_Projects_ProjectId",
                table: "Tasks",
                column: "ProjectId",
                principalTable: "Projects",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM "Projects" WHERE NOT "IsDefault")
                       OR EXISTS (SELECT 1 FROM "Tasks" WHERE "TaskCodePrefix" <> 'WF') THEN
                        RAISE EXCEPTION 'Yeni proje verileri mevcut. Geri alma için doğrulanmış yedeği kullanın.';
                    END IF;
                END $$;
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_Tasks_AspNetUsers_AssigneeId",
                table: "Tasks");

            migrationBuilder.DropForeignKey(
                name: "FK_Tasks_Projects_ProjectId",
                table: "Tasks");

            migrationBuilder.DropTable(
                name: "ProjectMembers");

            migrationBuilder.DropTable(
                name: "Projects");

            migrationBuilder.DropIndex(
                name: "IX_Tasks_AssigneeId",
                table: "Tasks");

            migrationBuilder.DropIndex(
                name: "IX_Tasks_ProjectId_CodeNumber",
                table: "Tasks");

            migrationBuilder.DropIndex(
                name: "IX_Tasks_TaskCodePrefix_CodeNumber",
                table: "Tasks");

            migrationBuilder.DropColumn(
                name: "AssigneeId",
                table: "Tasks");

            migrationBuilder.DropColumn(
                name: "ProjectId",
                table: "Tasks");

            migrationBuilder.DropColumn(
                name: "TaskCodePrefix",
                table: "Tasks");

            migrationBuilder.CreateIndex(
                name: "IX_Tasks_CodeNumber",
                table: "Tasks",
                column: "CodeNumber",
                unique: true);
        }
    }
}
