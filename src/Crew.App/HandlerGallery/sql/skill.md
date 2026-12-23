# SQL files (.sql)

Crew runs `.sql` files on a database the developer picked in the Git tab's **Run configuration** tab. That choice lives
in Crew, not in the repository: there is no header comment, `-- @db` marker or `.env` line that picks the database,
and no parameters (`:id`, `${var}`, `?` are sent to the database as written). A new `.sql` file in the repository uses
the repository's last SQL run configuration.

## You can't connect to it

The connection (and its password) stays in Crew. When the open file is a `.sql`, Ask Claude's prompt carries its
database: the engine, the database name, its tables with their columns, and its foreign keys. Write SQL for **that
engine** with **those names**. A table or column that isn't there won't work: say so, or create it in the script.
Don't put connection strings or passwords in the file.

## Engines

PostgreSQL, MySQL (and MariaDB), SQL Server, SQLite. Use the engine's own syntax: quoting (`"name"`, `` `name` ``,
`[name]`), `LIMIT` against `TOP`, `RETURNING`, `AUTOINCREMENT` / `SERIAL` / `IDENTITY`, upserts.

## How Crew runs it

- **Run** (Ctrl+Shift+F10) runs the selection, else the statement at the cursor; in the Script mode, or when the
  file isn't open, the whole file. So keep **one statement per query**, each ending with `;`, with a blank line
  between them, so the developer can run any one of them on its own.
- Statements split at `;`, never inside strings, quoted names, comments or PostgreSQL `$tag$` bodies.
  SQL Server: batches between `GO` lines (a CREATE PROCEDURE/FUNCTION/TRIGGER/VIEW takes its whole batch). MySQL:
  `DELIMITER` lines work. A SQLite trigger's `BEGIN … END` and a PostgreSQL `BEGIN ATOMIC` body stay whole.
- No transaction by default: each statement commits on its own. When the run configuration has **Rollback** on, or
  the connection is read only, everything runs in one transaction that is rolled back, and `BEGIN`/`COMMIT` in the
  file are skipped. The first error stops the run and points at its line.
- Results show in the bottom panel (a tab per result set, at most the configuration's row limit, 500 by default)
  with a Messages tab (rows affected, times, errors).
- A connection marked **Prod** asks before a script that writes. Read only connections refuse writes.

## Writing a script

- A change that deletes or rewrites data: put a `SELECT` showing what it touches first, and wrap the change in an
  explicit transaction only when the engine and the developer want one.
- Migrations that must run again safely: `CREATE TABLE IF NOT EXISTS`, `DROP … IF EXISTS` (SQL Server:
  `IF OBJECT_ID(…) IS NULL`).
- Comments: `-- ` (MySQL needs the space after `--`) and `/* … */`.

## The SQL viewer

The file's Preview shows its database: the tables (browse rows, edit them through Review → Apply, export, copy,
duplicate, rename, truncate, drop) and **Show UML**, the tables as a diagram. Point the developer there when they want
to look at data; it doesn't change the file.
