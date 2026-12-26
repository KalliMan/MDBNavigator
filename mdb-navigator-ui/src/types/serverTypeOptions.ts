export enum ServerType {
  None = '',
  PostgreSQL = 'PostgreSQL',
  MSSQLServer = 'MS SQL Server',
  MySQL = 'MySQL',
  SQLite = 'SQLite',
  MongoDB = 'MongoDB'
}

// The server types the connect dialog offers: those with a provider on the API. What a connection then offers depends
// on its provider's features (connect result; see features/connect/connectionFeatures.ts).
export const serverTypeOptions = [
  { text: '', value: ServerType.None },
  { text: 'PostgreSQL', value: ServerType.PostgreSQL },
  { text: 'MS SQL Server', value: ServerType.MSSQLServer },
  { text: 'MySQL / MariaDB', value: ServerType.MySQL },
  { text: 'SQLite', value: ServerType.SQLite },
  { text: 'MongoDB', value: ServerType.MongoDB },
];

// The entries of the connect dialog. SQLite only where the server has a folder for its files (AuthSettings.sqliteEnabled);
// also when the dialog already shows it (a reconnect after the administrator took the folder away), or the box would be empty.
export function offeredServerTypes(sqliteOffered: boolean, current: ServerType): { text: string; value: ServerType }[] {
  return serverTypeOptions.filter(o => o.value !== ServerType.SQLite || sqliteOffered || current === ServerType.SQLite);
}

// A server type's name on screen, as the connect dialog has it.
export function serverTypeText(serverType: ServerType): string {
  return serverTypeOptions.find(o => o.value === serverType)?.text ?? serverType;
}
