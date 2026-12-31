namespace MDBNavigator.Providers.Abstractions
{
    // What a provider can do beyond connecting and browsing the tree (databases, tables, views, procedures, functions,
    // a table's definition), which every provider can. The connect result lists them by name, and the UI offers only
    // what the connection's provider declares, so it never shows an action that fails. A client part behind a feature
    // its provider doesn't declare throws FeatureNotAvailableException (400). See docs/specs/sql-server.md, decision 12.
    // The Copy Table and Import CSV dialogs and the assistant read the completion schema, so a provider declares
    // Autocomplete before CopyTable, ImportCsv or Assistant.
    // Keep in sync with the UI type DatabaseFeature (mdb-navigator-ui/src/models/connect/databaseFeature.ts).
    public enum DatabaseFeature
    {
        // Running a script (POST databaseCommand without a plan): streamed results, notices, Stop.
        RunQueries,
        // Scripts generated from the tree (GET databaseCommand/{script}).
        Scripts,
        // The editor's names (GET databaseSchema/completion).
        Autocomplete,
        // The AI assistant (POST assistant).
        Assistant,
        // The ER diagram (GET databaseSchema/diagram).
        Diagram,
        // Explain and Explain Analyze (POST databaseCommand with a plan). SQLite has only Explain (sqlDialect.ts, hasAnalyze).
        Plan,
        // Sessions, locks, table sizes and End session (serverActivity/sessions, locks, tableSizes, terminate).
        ServerActivity,
        // Cancelling another session's query (POST serverActivity/cancel).
        CancelQuery,
        // Edit Data (tableData/rows, script, apply).
        EditData,
        // Copying a table into a connection of the same server type (POST tableCopy).
        CopyTable,
        // Importing a CSV file (csvImport/script and import; the preview needs no database).
        ImportCsv,
        // Its tables can be read in shared types, so they can be copied to a server of another type that has CopyFromOtherTypes.
        CopyToOtherTypes,
        // It can make and fill tables from shared types, so it can be the target of such a copy. Apart from the one above, because a
        // provider can have one half without the other: SQLite files that may only be read (docs/specs/copy-across-types.md, decision 15).
        CopyFromOtherTypes,
        // Scripts that create, rename and drop whole databases (GET databaseCommand/{create,rename,drop}DatabaseScript). The generator
        // then has IDatabaseScriptGenerator.
        DatabaseScripts
    }
}
