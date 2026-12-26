export interface View {
  databaseSchema: string;
  name: string;
  // MongoDB: the collection or view it reads, and each stage of its pipeline as text. Missing elsewhere, and when the user may not see them.
  viewOn?: string;
  pipeline?: string[];
}