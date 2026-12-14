// One cell of a streamed result, exactly as the server sends it.
// Keep in sync with the providers' converters, which produce these shapes:
// src/Providers/MDBNavigator.Providers.PostgreSQL/JsonCellValue.cs and
// src/Providers/MDBNavigator.Providers.SqlServer/SqlServerCellValue.cs.
// - string: text, and values JSON can't carry exactly or has no form for (numeric, bigint, NaN/Infinity,
//   dates and times, uuid, bytea as \x hex, interval, inet, ranges, ...; SQL Server: bigint, decimal, money,
//   dates and times, uniqueidentifier, binary as 0x hex)
// - number: integers and finite floats
// - boolean
// - null: SQL NULL
// - array: PostgreSQL arrays (element by element)
// - object: hstore (key/value pairs)
export type CellValue =
  | string
  | number
  | boolean
  | null
  | CellValue[]
  | { [key: string]: CellValue };
