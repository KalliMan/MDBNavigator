// The text of a table, view, procedure or function in the tree: "schema.name", or only the name where the server type has
// no schemas inside a database (MySQL and MariaDB: the schema would be the database's own name, which the tree already shows).
export function objectText(databaseSchema: string, name: string, showSchema: boolean): string {
  return showSchema ? `${databaseSchema}.${name}` : name
}
