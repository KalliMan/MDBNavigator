import { hasSchemas, SqlDialect } from '../../models/connect/sqlDialect'

// The text of "New query" for a database: a template to fill in. Without schemas (MySQL and MariaDB) there is only the table.
export function newQueryText(dialect: SqlDialect, schema: string): string {
  if (dialect.newQueryText) {
    return dialect.newQueryText
  }
  return hasSchemas(dialect) ? `SELECT * FROM ${schema || '{Schema}'}.{TableName}` : 'SELECT * FROM {TableName}'
}
