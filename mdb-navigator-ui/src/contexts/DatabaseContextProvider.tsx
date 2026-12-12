import CommandQueryContextProvider from "./commandQuery/CommandQueryContextProvider";
import DatabaseCommandContextProvider from "./databaseCommand/DatabaseCommandContextProvider";
import DatabaseConnectContextProvider from "./databaseServerConnect/DatabaseServerConnectContextProvider";
import DatabaseSchemaContextProvider from "./databaseSchema/DatabaseSchemaContextProvider";
import WorkspaceViewsProvider from "./workspaceViews/WorkspaceViewsProvider";

export default function DatabaseServerContextProvider({ children }: React.PropsWithChildren) {
  return (
    <DatabaseConnectContextProvider>
      <DatabaseSchemaContextProvider>
        <DatabaseCommandContextProvider>
          <CommandQueryContextProvider>
            <WorkspaceViewsProvider>
              {children}
            </WorkspaceViewsProvider>
          </CommandQueryContextProvider>
        </DatabaseCommandContextProvider>
      </DatabaseSchemaContextProvider>
    </DatabaseConnectContextProvider>
  );
}
