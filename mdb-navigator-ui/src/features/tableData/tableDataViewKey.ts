// One Edit Data tab per table: the key the tab is opened under (the menu) and reports its unsaved changes under (the view).
export function tableDataViewKey(connectionId: string, databaseName: string, schema: string, table: string): string {
  return `tableData:${connectionId}:${databaseName}:${schema}.${table}`;
}
