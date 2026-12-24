using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WorkFlow.Mvc.Migrations
{
    /// <inheritdoc />
    public partial class UseShortDefaultProjectCodes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                LOCK TABLE "Projects" IN ACCESS EXCLUSIVE MODE;
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM "Projects" WHERE "Code" <> upper("Code"))
                       OR EXISTS (SELECT 1 FROM "Projects" WHERE upper("Code") = 'WF'
                           AND (NOT "IsDefault" OR "OwnerId" IS NULL))
                       OR EXISTS (SELECT 1 FROM "Projects" WHERE NOT "IsDefault" AND upper("TaskCodePrefix") = 'WF')
                       OR EXISTS (SELECT 1 FROM "Projects" WHERE "IsDefault" AND "OwnerId" IS NOT NULL
                           AND "TaskCodePrefix" <> 'WF')
                       OR EXISTS (SELECT 1 FROM "Projects" WHERE "Code" <> 'WF' GROUP BY upper("Code") HAVING count(*) > 1)
                       OR EXISTS (SELECT 1 FROM "Projects" WHERE "IsDefault" AND "OwnerId" IS NOT NULL
                           GROUP BY "OwnerId" HAVING count(*) > 1)
                       OR EXISTS (SELECT 1 FROM "Projects" WHERE "Code" LIKE 'WFDEFAULT%'
                           AND (NOT "IsDefault" OR "OwnerId" IS NULL
                               OR "Code" <> 'WFDEFAULT' || upper(substr(md5("OwnerId"), 1, 20)))) THEN
                        RAISE EXCEPTION 'Varsayılan proje kodu geçişi için kod ve sahiplik çakışmalarını inceleyin.';
                    END IF;
                END $$;
                """);

            migrationBuilder.DropIndex(
                name: "IX_Projects_Code",
                table: "Projects");

            migrationBuilder.CreateIndex(
                name: "IX_Projects_Code",
                table: "Projects",
                column: "Code",
                unique: true,
                filter: "\"Code\" <> 'WF'");

            migrationBuilder.Sql("""
                UPDATE "Projects"
                SET "Code" = 'WF'
                WHERE "IsDefault" AND "OwnerId" IS NOT NULL
                    AND "Code" = 'WFDEFAULT' || upper(substr(md5("OwnerId"), 1, 20));
                """);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Projects_Code",
                table: "Projects",
                sql: "\"Code\" = upper(\"Code\") AND (\"Code\" <> 'WF' OR (\"IsDefault\" AND \"OwnerId\" IS NOT NULL))");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                LOCK TABLE "Projects" IN ACCESS EXCLUSIVE MODE;
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM "Projects" WHERE "Code" = 'WF') THEN
                        RAISE EXCEPTION 'WF proje kodları mevcut. Geri alma için doğrulanmış yedeği kullanın.';
                    END IF;
                END $$;
                """);

            migrationBuilder.DropIndex(
                name: "IX_Projects_Code",
                table: "Projects");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Projects_Code",
                table: "Projects");

            migrationBuilder.CreateIndex(
                name: "IX_Projects_Code",
                table: "Projects",
                column: "Code",
                unique: true);
        }
    }
}
