import { CellValue } from '../../models/databaseCommand/result/cellValue';
import { parseMariaDbPlan } from './mariadbPlan';
import { parseMySqlPlan } from './mysqlPlan';
import { parsePlan } from './queryPlan';
import type { PlanParseResult } from './queryPlan';
import { parseShowplan } from './showplan';

// The plan cell, read by the reader of its format. The plan column's type names the format (docs/api.md, "plan"), so a plan
// stays readable after its server is disconnected: "json" PostgreSQL's EXPLAIN, "xml" SQL Server's showplan, "mysql-json"
// and "mariadb-json" those servers' EXPLAIN FORMAT=JSON. Any other type is read as PostgreSQL's, as before there were others.
export function parsePlanCell(format: string | undefined, cell: CellValue): PlanParseResult {
  switch (format) {
    case 'xml':
      return parseShowplan(cell);
    case 'mysql-json':
      return parseMySqlPlan(cell);
    case 'mariadb-json':
      return parseMariaDbPlan(cell);
    default:
      return parsePlan(cell);
  }
}
