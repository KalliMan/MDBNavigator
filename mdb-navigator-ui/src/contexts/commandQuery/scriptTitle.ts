import type { DatabaseServerConnection } from "../databaseServerConnect/DatabaseServerConnectReducer";
import { dialectOf } from "../../features/connect/connectionFeatures";
import { objectText } from "../../features/databaseTreeView/objectText";
import { hasSchemas } from "../../models/connect/sqlDialect";

// A script's tab is named like its object in the tree: "public.film", on MySQL, MariaDB and SQLite only "film".
export function scriptTitle(connections: DatabaseServerConnection[], connectionId: string, schema: string, name: string): string {
  return objectText(schema, name, hasSchemas(dialectOf(connections, connectionId)));
}
