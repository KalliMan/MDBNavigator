// PostgreSQL's long standard type names and the aliases it accepts for them.
const shortNames: Record<string, string> = {
  'character varying': 'varchar',
  'character': 'char',
  'timestamp without time zone': 'timestamp',
  'timestamp with time zone': 'timestamptz',
  'time without time zone': 'time',
  'time with time zone': 'timetz',
}

// SQL Server's max (nvarchar(max), varbinary(max)): the API sends -1, as SQL Server's catalog does. PostgreSQL never
// sends a negative length.
const MAX_LENGTH = -1

// Lower-case, except a type that lists values (MySQL's enum('PG-13'), set('a','B')): their case matters.
function lowerCase(dataType: string): string {
  return dataType.includes("'") ? dataType : dataType.toLowerCase()
}

function withLength(name: string, maxLength?: number): string {
  if (maxLength === MAX_LENGTH) {
    return `${name}(max)`
  }
  return typeof maxLength === 'number' && maxLength > 0 ? `${name}(${maxLength})` : name
}

// A column's type as the tree shows it: lower-case, with PostgreSQL's long standard names shortened to the
// aliases PostgreSQL itself accepts. Names it doesn't know are only lower-cased. SQL Server's names are lower-case
// already and have no long forms, so they only get their length.
// MySQL and MariaDB send the full type as the server writes it ("int unsigned", "enum('A','b''c')"), with no length of its own.
export function shortTypeName(dataType: string, maxLength?: number): string {
  const lower = lowerCase(dataType)
  return withLength(shortNames[lower] ?? lower, maxLength)
}

// The same without shortening, for the tooltip.
export function fullTypeName(dataType: string, maxLength?: number): string {
  return withLength(lowerCase(dataType), maxLength)
}
