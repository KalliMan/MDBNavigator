import { describe, expect, it } from 'vitest';
import { parsePlanCell } from './parsePlanCell';

const server = (format: string | undefined, cell: string) => {
  const result = parsePlanCell(format, cell);
  return 'plan' in result ? result.plan.server : result.error;
};

describe('parsePlanCell', () => {
  it("reads each format with its server's reader", () => {
    expect(server('json', '[{"Plan": {"Node Type": "Result", "Total Cost": 0.01}}]')).toBe('PostgreSQL');
    expect(server(undefined, '[{"Plan": {"Node Type": "Result", "Total Cost": 0.01}}]')).toBe('PostgreSQL');
    expect(server('mysql-json', '{"operation": "Rows fetched before execution", "estimated_rows": 1}')).toBe('MySQL');
    expect(server('mariadb-json', '{"query_block": {"select_id": 1, "table": {"message": "No tables used"}}}')).toBe('MariaDB');
    expect(server('sqlite-json', '[{"id": 1, "parent": 0, "detail": "SCAN CONSTANT ROW"}]')).toBe('SQLite');
    expect(server('oracle-json', '{"steps": [{"id": 0, "operation": "SELECT STATEMENT"}]}')).toBe('Oracle');
    expect(server('xml', '<ShowPlanXML xmlns="http://schemas.microsoft.com/sqlserver/2004/07/showplan"></ShowPlanXML>'))
      .toBe("The plan couldn't be read: it has no steps.");
  });

  it("doesn't read one server's plan as another's", () => {
    expect(server('mysql-json', '{"query_block": {"select_id": 1}}')).toBe("The plan couldn't be read: unexpected format.");
    expect(server('mariadb-json', '{"operation": "Table scan on t"}')).toBe("The plan couldn't be read: unexpected format.");
    expect(server('sqlite-json', '{"query_block": {"select_id": 1}}')).toBe("The plan couldn't be read: unexpected format.");
    expect(server('oracle-json', '[{"id": 1, "parent": 0, "detail": "SCAN film"}]')).toBe("The plan couldn't be read: unexpected format.");
    expect(server('json', '{"operation": "Table scan on t"}')).toBe("The plan couldn't be read: unexpected format.");
  });
});
