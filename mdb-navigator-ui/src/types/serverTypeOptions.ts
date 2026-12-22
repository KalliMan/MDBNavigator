export enum ServerType {
  None = '',
  PostgreSQL = 'PostgreSQL',
  MSSQLServer = 'MS SQL Server',
  MySQL = 'MySQL'
}

// The server types the connect dialog offers: those with a provider on the API. What a connection then offers depends
// on its provider's features (connect result; see features/connect/connectionFeatures.ts).
export const serverTypeOptions = [
  { text: '', value: ServerType.None },
  { text: 'PostgreSQL', value: ServerType.PostgreSQL },
  { text: 'MS SQL Server', value: ServerType.MSSQLServer },
  { text: 'MySQL / MariaDB', value: ServerType.MySQL },
];
