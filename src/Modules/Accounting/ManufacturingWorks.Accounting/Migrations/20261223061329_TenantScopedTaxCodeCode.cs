using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Accounting.Migrations
{
    /// <inheritdoc />
    public partial class TenantScopedTaxCodeCode : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_tax_codes_tenant_id_legal_entity_id_code",
                schema: "accounting",
                table: "tax_codes");

            migrationBuilder.Sql("""
                DO $migration$
                DECLARE
                    duplicate RECORD;
                    suffix TEXT;
                    candidate TEXT;
                    attempt INTEGER;
                BEGIN
                    FOR duplicate IN
                        SELECT id,
                               tenant_id,
                               legal_entity_id,
                               code,
                               ROW_NUMBER() OVER (
                                   PARTITION BY tenant_id, code
                                   ORDER BY is_active DESC, legal_entity_id, id) AS duplicate_rank
                        FROM accounting.tax_codes
                    LOOP
                        IF duplicate.duplicate_rank > 1 THEN
                            attempt := 0;
                            LOOP
                                attempt := attempt + 1;
                                suffix := '-' || SUBSTRING(REPLACE(duplicate.legal_entity_id::text, '-', '') FROM 1 FOR 6);
                                IF attempt > 1 THEN
                                    suffix := suffix || attempt::text;
                                END IF;
                                candidate := LEFT(duplicate.code, 32 - LENGTH(suffix)) || suffix;
                                EXIT WHEN NOT EXISTS (
                                    SELECT 1
                                    FROM accounting.tax_codes existing
                                    WHERE existing.tenant_id = duplicate.tenant_id
                                      AND existing.code = candidate
                                      AND existing.id <> duplicate.id);
                            END LOOP;

                            UPDATE accounting.tax_codes
                            SET code = candidate
                            WHERE id = duplicate.id;

                            UPDATE masterdata.item_company_settings
                            SET default_tax_code = candidate
                            WHERE tenant_id = duplicate.tenant_id
                              AND legal_entity_id = duplicate.legal_entity_id
                              AND default_tax_code = duplicate.code;

                            UPDATE masterdata.item_company_settings
                            SET purchasing_tax_code = candidate
                            WHERE tenant_id = duplicate.tenant_id
                              AND legal_entity_id = duplicate.legal_entity_id
                              AND purchasing_tax_code = duplicate.code;

                            UPDATE masterdata.item_company_settings
                            SET sales_tax_code = candidate
                            WHERE tenant_id = duplicate.tenant_id
                              AND legal_entity_id = duplicate.legal_entity_id
                              AND sales_tax_code = duplicate.code;

                            UPDATE masterdata.customer_profiles
                            SET tax_code = candidate
                            WHERE tenant_id = duplicate.tenant_id
                              AND legal_entity_id = duplicate.legal_entity_id
                              AND tax_code = duplicate.code;
                        END IF;
                    END LOOP;
                END
                $migration$;
                """);

            migrationBuilder.CreateIndex(
                name: "ix_tax_codes_tenant_id_code",
                schema: "accounting",
                table: "tax_codes",
                columns: new[] { "tenant_id", "code" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_tax_codes_tenant_id_code",
                schema: "accounting",
                table: "tax_codes");

            migrationBuilder.CreateIndex(
                name: "ix_tax_codes_tenant_id_legal_entity_id_code",
                schema: "accounting",
                table: "tax_codes",
                columns: new[] { "tenant_id", "legal_entity_id", "code" },
                unique: true);
        }
    }
}
