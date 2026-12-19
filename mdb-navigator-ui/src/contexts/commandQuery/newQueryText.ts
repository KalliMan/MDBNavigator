// The text of "New query" for a database: a template to fill in. Without schemas (MySQL and MariaDB) there is only the table.
export function newQueryText(schema: string, showSchema: boolean): string {
  return showSchema ? `SELECT * FROM ${schema || '{Schema}'}.{TableName}` : 'SELECT * FROM {TableName}'
}
