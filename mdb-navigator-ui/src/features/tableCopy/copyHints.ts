// "A new table": what it gets, and what it doesn't. In both dialogs, Copy Table and Copy Tables.
export const CREATE_HINT = 'Columns, types, NOT NULL, defaults, identity and generated columns, and the primary key. Indexes, foreign keys, other constraints and triggers are not copied.';
export const CREATE_HINT_WITH_CHECKS = "The table's own definition: columns, types, NOT NULL, defaults, checks, UNIQUE, generated columns and the primary key. Foreign keys, other indexes and triggers are not copied.";
export const CREATE_HINT_ACROSS_TYPES = 'Columns with types of the other database, NOT NULL, the primary key and automatic numbering. The review shows them, and what is not copied, before anything is written.';
// Copy Tables only: into tables that are there.
export const APPEND_HINT = 'Columns are matched by name, and source columns without a match are left out. Tables that others refer to come first.';
export const REPLACE_HINT = 'Deletes all rows of the picked tables first, then copies. If a copy fails after that, its table stays empty.';
