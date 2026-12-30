export interface Table {
  databaseSchema: string;
  name: string;
  // A piece of a partitioned table, which PostgreSQL lists as a table of its own.
  isPartition: boolean;
}
