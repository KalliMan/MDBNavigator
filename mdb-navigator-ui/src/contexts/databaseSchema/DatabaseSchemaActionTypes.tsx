import { DatabasesDetails } from "../../models/schema/database/databasesDetails";
import { PackagesDetails } from "../../models/schema/package/packagesDetails";
import { ProceduresDetails } from "../../models/schema/procedure/proceduresDetails";
import TableDefinitionDetails from "../../models/schema/table/tableDefinitionDetails";
import { TablesDetails } from "../../models/schema/table/tablesDetails";
import { ViewDetails } from "../../models/schema/view/viewsDetails";
import { DatabaseSchema } from "./DatabaseSchemaReducer";

export enum DatabaseSchemaErrorScope {
  Databases = "databases",
  Tables = "tables",
  TableDefinition = "tableDefinition",
  Procedures = "procedures",
  Functions = "functions",
  Packages = "packages",
  Views = "views",
}

export enum DatabaseSchemaActionTypes {
  Loading = 'schema/loading',
  DatabasesLoading = 'schema/databasesLoading',
  AddedSchema = 'schema/addedSchema',
  RemovedSchema = 'schema/removedSchema',
  FetchedDatabases = 'schema/fetchedDatabases',

  FetchedTables = 'schema/fetchedTables',
  FetchedTableDefinition = 'schema/fetchedTableDefinition',

  FetchedStoredProcedures = 'schema/fetchedStoredProcedures',
  FetchedFunctions = 'schema/fetchedFunctions',
  FetchedPackages = 'schema/fetchedPackages',
  FetchedViews = 'schema/fetchedViews',
  ResetTables = 'schema/resetTables',
  ResetStoredProcedures = 'schema/resetStoredProcedures',
  ResetFunctions = 'schema/resetFunctions',
  ResetPackages = 'schema/resetPackages',
  ResetViews = 'schema/resetViews',
  Error = 'schema/error'
}

export type LoadingAction = {
  type: DatabaseSchemaActionTypes.Loading;
};

// payload: connectionId. Marks one connection's database list as loading (the query bar's database menu shows it).
export type DatabasesLoadingAction = {
  type: DatabaseSchemaActionTypes.DatabasesLoading;
  payload: string;
};

export type AddedSchemaAction = {
  type: DatabaseSchemaActionTypes.AddedSchema;
  payload: DatabaseSchema;
};

// payload: connectionId
export type RemovedSchemaAction = {
  type: DatabaseSchemaActionTypes.RemovedSchema;
  payload: string;
};

export type FetchedDatabasesAction = {
  type: DatabaseSchemaActionTypes.FetchedDatabases;
  payload: DatabasesDetails;
};

export type FetchedTablesAction = {
  type: DatabaseSchemaActionTypes.FetchedTables;
  payload: TablesDetails;
};

export type FetchedTableDefinitionAction = {
  type: DatabaseSchemaActionTypes.FetchedTableDefinition;
  payload: TableDefinitionDetails;
};

export type FetchedStoredProceduresAction = {
  type: DatabaseSchemaActionTypes.FetchedStoredProcedures;
  payload: ProceduresDetails;
};

export type FetchedFunctionsAction = {
  type: DatabaseSchemaActionTypes.FetchedFunctions;
  payload: ProceduresDetails;
};

export type FetchedPackagesAction = {
  type: DatabaseSchemaActionTypes.FetchedPackages;
  payload: PackagesDetails;
};

export type FetchedViewsAction = {
  type: DatabaseSchemaActionTypes.FetchedViews;
  payload: ViewDetails;
};

export type ResetTablesAction = {
  type: DatabaseSchemaActionTypes.ResetTables;
  payload: {
    connectionId: string;
    databaseName: string;
  };
};

export type ResetStoredProceduresAction = {
  type: DatabaseSchemaActionTypes.ResetStoredProcedures;
  payload: {
    connectionId: string;
    databaseName: string;
  };
};

export type ResetFunctionsAction = {
  type: DatabaseSchemaActionTypes.ResetFunctions;
  payload: {
    connectionId: string;
    databaseName: string;
  };
};

export type ResetPackagesAction = {
  type: DatabaseSchemaActionTypes.ResetPackages;
  payload: {
    connectionId: string;
    databaseName: string;
  };
};

export type ResetViewsAction = {
  type: DatabaseSchemaActionTypes.ResetViews;
  payload: {
    connectionId: string;
    databaseName: string;
  };
};

export type ErrorDatabaseSchemaActionAction = {
  type: DatabaseSchemaActionTypes.Error;
  payload: {
    message: string;
    connectionId?: string;
    databaseName?: string;
    tableName?: string;
    databaseSchema?: string;
    scope?: DatabaseSchemaErrorScope;
  };
};

export type DatabaseSchemaActions = LoadingAction
  | DatabasesLoadingAction
  | AddedSchemaAction
  | RemovedSchemaAction
  | FetchedDatabasesAction

  | FetchedTablesAction
  | FetchedTableDefinitionAction

  | FetchedStoredProceduresAction
  | FetchedFunctionsAction
  | FetchedPackagesAction
  | FetchedViewsAction
  | ResetTablesAction
  | ResetStoredProceduresAction
  | ResetFunctionsAction
  | ResetPackagesAction
  | ResetViewsAction
  | ErrorDatabaseSchemaActionAction;