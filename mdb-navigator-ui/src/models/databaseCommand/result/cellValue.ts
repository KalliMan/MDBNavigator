// One cell of a streamed result, exactly as the server sends it.
// Keep in sync with the providers' converters, which produce these shapes:
// src/Providers/MDBNavigator.Providers.PostgreSQL/Queries/JsonCellValue.cs,
// src/Providers/MDBNavigator.Providers.SqlServer/Queries/SqlServerCellValue.cs,
// src/Providers/MDBNavigator.Providers.MySql/Queries/MySqlCellValue.cs,
// src/Providers/MDBNavigator.Providers.Sqlite/Queries/SqliteCellValue.cs,
// src/Providers/MDBNavigator.Providers.MongoDb/Queries/MongoCellValue.cs and
// src/Providers/MDBNavigator.Providers.Oracle/Queries/OracleCellValue.cs.
// - string: text, and values JSON can't carry exactly or has no form for (numeric, bigint, NaN/Infinity,
//   dates and times, uuid, bytea as \x hex, interval, inet, ranges, ...; SQL Server: bigint, decimal, money,
//   dates and times, uniqueidentifier, binary as 0x hex;
//   MySQL and MariaDB: bigint (unsigned too) and decimal, dates and times (time goes from -838:59:59 to 838:59:59),
//   binary, geometry and MariaDB's vector as 0x hex, MySQL's vector as a JSON array;
//   SQLite: integers beyond 2^53 - 1, infinity, blobs as 0x hex;
//   MongoDB: long beyond 2^53 - 1, decimal, NaN/Infinity, dates as 2026-01-02T03:04:05.000Z, ObjectId, UUID, binary as 0x hex,
//   Timestamp(5, 1), MinKey(), MaxKey(), /pattern/flags, and nested documents and lists as JSON text;
//   Oracle: NUMBER of more than 9 digits or with decimals, dates and times (a DATE has its time, a year before 1 a
//   minus), intervals, RAW and BLOB as hex without 0x, VECTOR as a JSON array, [cursor] and [SCHEMA.TYPE] for what
//   can't be shown)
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
