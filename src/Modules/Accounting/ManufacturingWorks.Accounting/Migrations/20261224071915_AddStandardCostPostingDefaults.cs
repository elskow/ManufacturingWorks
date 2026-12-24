using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Accounting.Migrations
{
    /// <inheritdoc />
    public partial class AddStandardCostPostingDefaults : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                INSERT INTO accounting.accounts
                    (id, tenant_id, legal_entity_id, version, code, name, account_type, normal_balance, is_control, control_kind, is_active, created_at)
                SELECT gen_random_uuid(), e.tenant_id, e.legal_entity_id, 1,
                       '5400', 'Standard Cost Variance', 'expense', 'debit', false, NULL, true, now()
                FROM (
                    SELECT DISTINCT tenant_id, legal_entity_id
                    FROM accounting.accounts
                    WHERE code IN ('1210', '1300')
                ) e
                WHERE EXISTS (
                    SELECT 1 FROM accounting.accounts a
                    WHERE a.tenant_id = e.tenant_id
                      AND a.legal_entity_id = e.legal_entity_id
                      AND a.code = '1210')
                  AND EXISTS (
                    SELECT 1 FROM accounting.accounts a
                    WHERE a.tenant_id = e.tenant_id
                      AND a.legal_entity_id = e.legal_entity_id
                      AND a.code = '1300')
                  AND NOT EXISTS (
                    SELECT 1 FROM accounting.accounts a
                    WHERE a.tenant_id = e.tenant_id
                      AND a.legal_entity_id = e.legal_entity_id
                      AND a.code = '5400')
                ON CONFLICT (tenant_id, legal_entity_id, code) DO NOTHING;

                INSERT INTO accounting.posting_rules
                    (id, tenant_id, rule_id, version, legal_entity_id, event_type, debit_account_id, credit_account_id, control_account_id, effective_from, superseded_at, is_active)
                SELECT gen_random_uuid(), e.tenant_id, gen_random_uuid(), 1, e.legal_entity_id, ev.event_type,
                       d.id, c.id, ctrl.id, now(), NULL, true
                FROM (
                    SELECT DISTINCT tenant_id, legal_entity_id
                    FROM accounting.accounts
                    WHERE code = '1300'
                ) e
                CROSS JOIN (
                    VALUES
                        ('inventory.purchase_price_variance_loss', '5400', '1210', '1210'),
                        ('inventory.purchase_price_variance_gain', '1210', '5400', '1210'),
                        ('inventory.standard_cost_revaluation_loss', '5400', '1300', '1300'),
                        ('inventory.standard_cost_revaluation_gain', '1300', '5400', '1300')
                ) AS ev(event_type, debit_code, credit_code, control_code)
                JOIN accounting.accounts d
                  ON d.tenant_id = e.tenant_id
                 AND d.legal_entity_id = e.legal_entity_id
                 AND d.code = ev.debit_code
                JOIN accounting.accounts c
                  ON c.tenant_id = e.tenant_id
                 AND c.legal_entity_id = e.legal_entity_id
                 AND c.code = ev.credit_code
                JOIN accounting.accounts ctrl
                  ON ctrl.tenant_id = e.tenant_id
                 AND ctrl.legal_entity_id = e.legal_entity_id
                 AND ctrl.code = ev.control_code
                WHERE NOT EXISTS (
                    SELECT 1 FROM accounting.posting_rules pr
                    WHERE pr.tenant_id = e.tenant_id
                      AND pr.legal_entity_id = e.legal_entity_id
                      AND pr.event_type = ev.event_type
                      AND pr.is_active);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                DELETE FROM accounting.posting_rules
                WHERE event_type IN (
                    'inventory.purchase_price_variance_loss',
                    'inventory.purchase_price_variance_gain',
                    'inventory.standard_cost_revaluation_loss',
                    'inventory.standard_cost_revaluation_gain');

                DELETE FROM accounting.accounts a
                WHERE a.code = '5400'
                  AND NOT EXISTS (
                      SELECT 1 FROM accounting.posting_rules pr
                      WHERE pr.debit_account_id = a.id
                         OR pr.credit_account_id = a.id
                         OR pr.control_account_id = a.id)
                  AND NOT EXISTS (
                      SELECT 1 FROM accounting.journal_lines jl
                      WHERE jl.account_id = a.id);
                """);
        }
    }
}
