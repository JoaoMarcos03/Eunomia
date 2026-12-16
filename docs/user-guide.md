# Eunomia user guide

Eunomia is a MySQL and MariaDB client for Windows, macOS and Linux, built for people who use HeidiSQL: the menus, shortcuts, dialogs and file formats (SQL export, CSV) follow HeidiSQL. The differences are listed at the end of this guide.

This is the beta (1.0.0-beta.2). Not there yet, among other things: PostgreSQL, SQL Server and SQLite, User manager, Bulk table editor, Generate data and Insert files. The menus only show what already works.

## Coming from HeidiSQL

- **Sessions and preferences**: on first start, if HeidiSQL is installed on this Windows machine, Eunomia offers to import everything that has an equivalent: sessions (folders, colours, SSH, SSL, statistics, last database used), favourites, shortcuts, preferences (startup, tree, grid, SQL editor, log, tabs, export, light or dark theme), the filter, sort order and hidden columns saved for each table, recent filters and the query history. Passwords go to the Credential Manager. HeidiSQL itself is not changed. Only the custom editor and grid colours, the language and the icon pack are left out. Almost everything applies straight away; tabs on several rows apply on the next start. Session Manager also has an **Import sessions from HeidiSQL** button (Start and "More"). A portable HeidiSQL keeps everything in `portable_settings.txt`: import that file with **File › Import settings file**.
- **Where things are**: the same window (tree on the left, Host/Database/Table/Data/Query tabs on the right, SQL log at the bottom), the same menus in the same order and the same shortcuts (F9, Ctrl+F9, Ctrl+Shift+F9, F5, F6, F7, Ctrl+T, Ctrl+E, Ctrl+D, Ctrl+Shift+F, F1, Ctrl+F8…). Shortcuts redefined in HeidiSQL come along with the import.
- **The toolbar** only has the everyday buttons: sessions, refresh, grid navigation and editing, new query, Run (with Stop next to it), Stop on errors, open and save files, Find and Replace, import/export and Preferences. Everything else is still in the menus and shortcuts.
- **The look** is cleaner: light and dark themes (Tools › Preferences › General › Theme, which can also follow Windows), the session colour shows as a bar and a soft background in the tree, the editor and the results, and the title bar follows the theme.

## Installing and starting

The executable is native (NativeAOT) on every system: no .NET installation is needed.

**Windows** (10 or 11, 64-bit):

- Portable package: unzip the folder and run `Eunomia.exe`. To keep everything next to the executable (USB stick), create a file named `portable_settings.json` with the content `{}` in the executable's folder (packages built with `-Portable` already include it): preferences are stored in it, sessions and `app.db` in the same folder, and journals, spill files and logs in the `data` subfolder. Passwords stay in the Windows Credential Manager.
- Session Manager opens on first start.

**macOS** (12 or later; `osx-arm64` for Apple Silicon, `osx-x64` for Intel):

- Unzip the `.zip` and drag `Eunomia.app` to Applications.
- The app is not signed by Apple: the first time, open it with right-click › Open (or System Settings › Privacy & Security › "Open Anyway"). Alternatively, in Terminal: `xattr -dr com.apple.quarantine /Applications/Eunomia.app`.
- Shortcuts use ⌘ where HeidiSQL uses Ctrl (⌘C, ⌘Enter, ⌘-click to add to the selection); Control keeps working. Passwords are stored in the Keychain, under the service "Eunomia".

**Linux** (native x64; arm64 with the runtime included):

- Extract the `.tar.gz` and run `eunomia/Eunomia`, or `eunomia/install.sh` to install it in your profile (no sudo): it goes to `~/.local/opt/eunomia`, with a menu entry and `~/.local/bin/Eunomia`.
- Needs a graphical session (X11, or Wayland with XWayland).
- Passwords are stored in the system keyring through the Secret Service (GNOME Keyring, KWallet 5.97+, KeePassXC). Without a keyring, Eunomia warns on startup and keeps passwords only until it closes: it never writes them to a file.
- Open and save dialogs are the system ones (`xdg-desktop-portal`); if there is none, a box to type the path appears instead.

### Where data is stored

| What | Where (normal install) |
| --- | --- |
| Preferences | `%APPDATA%\Eunomia\settings.json` |
| Saved sessions (no passwords) | `%APPDATA%\Eunomia\sessions.json` |
| Query history, filters, favourites, diagram layouts | `%APPDATA%\Eunomia\app.db` |
| Passwords | Windows Credential Manager (`Eunomia/…` entries); keys and larger secrets in `%APPDATA%\Eunomia\secrets`, encrypted with DPAPI |
| Unsaved query tabs (restored after a crash) | `%LOCALAPPDATA%\Eunomia\tabs` |
| Interrupted imports (resume) | `%LOCALAPPDATA%\Eunomia\jobs` |
| Large results spilled to disk | `%LOCALAPPDATA%\Eunomia\spill` (cleaned on startup) |
| Diagnostic log and crash reports | `%LOCALAPPDATA%\Eunomia\logs` |

On macOS everything lives in `~/Library/Application Support/Eunomia`. On Linux, preferences, sessions and `app.db` live in `~/.config/Eunomia` (or `$XDG_CONFIG_HOME`) and the rest in `~/.local/share/Eunomia` (or `$XDG_DATA_HOME`); on both, the folders are readable only by their owner.

`settings.json` and `sessions.json` keep the previous version in `.bak`: a damaged file (power cut, full disk) is set aside with a `.corrupt-<date>` suffix and Eunomia goes back to the previous copy, with a warning in the SQL log. Two Eunomia windows open at the same time do not delete each other's sessions: when saving, the changes from both are merged.

Nothing leaves the machine except the connections you open and the update check below; there is no telemetry.

### Update check

When Eunomia starts it asks GitHub whether there is a newer release, at most once a day and without delaying the window: a few seconds after it opens, one anonymous HTTPS `GET` to `api.github.com/repos/JoaoMarcos03/Eunomia/releases`. The request carries only `User-Agent: Eunomia/<version>` (no account, token, cookie, machine name, sessions or anything else), and GitHub sees the computer's IP address as with any web page. The answer is limited to 4 MB and 15 s; if there is no network, it fails quietly (a line in the diagnostic log) and is tried again on the next start.

When a newer version exists, a bar under the toolbar says so, with:

- **Open release page**: the release on `github.com/JoaoMarcos03/Eunomia/releases` in the browser (no other page is ever opened). Eunomia never downloads or installs anything itself.
- **Skip this version**: no bar for that version; a newer one shows it again.
- **Turn off update checks**: no more requests at startup.
- **×**: hides the bar until the next start.

Pre-release builds (`-beta`, `-rc`…) are told about pre-releases and releases; release builds only about releases. A build made from source without a CI build number is told only about higher versions.

**Help › Check for updates** asks GitHub at once (even with the startup check off): it shows the bar, also for a version you skipped, or says in the SQL log that this is the latest version. **Preferences › General › Check for updates on startup** turns the startup check on or off. The time of the last answer and the newest release found are kept in `settings.json` (`updates`).

## Sessions

- **File › Session manager**: folders, colours, filter, New/Save/Delete/Duplicate/Rename, drag between folders and per-session statistics.
- **Preferences › General**: "Automatically reconnect to previously opened sessions on startup" reconnects, on startup, the sessions that were open when the app closed; "Restore last used database on startup" selects the last database used again.
- **File › Import settings file**: imports a HeidiSQL settings file (sessions, folders, shortcuts, favourites). Passwords go to the Credential Manager; afterwards, delete the file exported from HeidiSQL, which holds them almost in plain text.
- **File › Export settings file** writes the sessions, folders, favourites and preferences to a JSON file that **Import settings file** reads on another Eunomia (another PC, a new installation). Passwords are never in the file: each imported session asks for its password on the first connection. Sessions that already exist (same folder and name) are left as they are; the preferences of the file replace the current ones, except the window position, recent files and last sessions.
- SSH: the tunnel is built in (no plink needed). The first connection to an SSH server shows its key for confirmation; a different key later blocks the connection. Works with the OpenSSH agent and with Pageant.
- TLS: by default the CA and the server name are verified; weaker levels have to be chosen by hand.
- Several sessions open at the same time, each with its own colour (in the tree, the editor and the results).
- **Environment** (Session Manager › Advanced): None, Development, Staging or Production. A session without its own **Background color** takes the environment's colour (green for Development, orange for Staging, red for Production), shown in the tree, the query tab bar, the editor, the results and a bar on the Data tab header; to change it, pick a background colour for the session. The query tab bar and the confirmation questions add the environment, for example "[production]".
- **Production sessions** (Session Manager › Advanced):
  - **On production, ask before anything that changes data or structure** (on by default; only for the Production environment): asks before writes from a query tab (DML/DDL; reads never ask), saving a row edited in the Data tab or in a result, saving the table editor or an object's code, Run SQL file (and resuming one), CSV import and copy table. Drop, Empty and Delete rows always ask. Turn it off for production sessions where the questions get in the way.
  - **Read-only session**: Eunomia only sends reads (SELECT, SHOW, EXPLAIN, USE, SET of session variables…); any statement that changes data or structure is refused before it leaves the computer, and the server is also put in read-only mode (`SET SESSION TRANSACTION READ ONLY`). The grid does not edit and the query tab bar says "(read-only)".
  - **Ask before running statements that change data or structure**: for sessions that need to write, asks before the same writes as "On production, ask…" above, on any environment, showing the session name and server.
- The Drop, Empty and Delete rows questions show the session and the server, so nothing gets deleted on the wrong server.
- **Log queries to file** (Session Manager › Advanced, with "DDL queries" and/or "DML queries"): statements that change structure or data (query tabs, grid edits, table editor, Drop/Empty) go to the chosen file, one per line with the time and the session, with passwords masked. It works as a record of what ran in production.

## Transactions

- As in HeidiSQL, each statement commits on its own (autocommit). `START TRANSACTION`/`BEGIN` in a query tab opens a transaction, which is only saved with `COMMIT`.
- While a transaction is open, the status bar shows **Transaction open** or, after changes, **Uncommitted changes** (in orange).
- Disconnecting the session or closing the window with uncommitted changes asks first: **Yes** runs `COMMIT`, **No** runs `ROLLBACK`, **Cancel** does not close.
- Saving a table or an object, or running Drop/Empty at that point, warns that the server commits the transaction before the DDL.
- If the connection drops with uncommitted changes, Eunomia warns that the server rolled them back (they were not saved). On a deadlock, the query tab warns that the whole transaction was rolled back.
- **Delete selected rows** with several rows deletes all of them or none (in a transaction of its own).

## Tree, Host tab and Database tab

- **Ctrl+D** goes to the tree; **Ctrl+E** to the Table filter. The filter accepts regular expressions and `;` as "or".
- **Quick open** (**Ctrl+Shift+O**, or Go to ▸ Quick open): type a few letters of a table, view, routine, trigger, event or database of any open session and Enter opens it as the tree does: tables and views on their Data tab, routines, triggers and events in their editor, databases on the Database tab (even when a query tab is in front). The letters only need to appear in order (`oi` finds `order_items`, `coh` finds `CustomerOrderHistory`); names that start with them, or where they start words, come first. `shop.ord` looks for `ord` only in databases matching `shop`. Each result shows its kind and its session › database. It searches what is already loaded: every database of the open sessions, and the objects of the databases opened in the tree (or by completion); expand a database once to include its objects. Ctrl+P is not used because it is HeidiSQL's Print.
- Choosing a table or view from the Host or Database tab opens it in the **Data tab**, with its rows; the structure is in the **Table** tab next to it. To open the structure first, as in HeidiSQL, turn off **Preferences › General › Open tables and views on their data**.
- The **★** button next to the filters shows only the favourite tables (filled star on an amber background while it is on). A favourite is marked with the star on the left of the table in the tree.
- The red **x** on the right of the filter boxes (or **Esc**) clears the filter.
- **Bottom filter panel** (Filter:, **Ctrl+Alt+F** shows or hides it): shows the rows with a value that contains the text, in upper or lower case.
  - `a;b` finds `a` or `b` (spaces around the `;` are ignored); `\;` is a `;` (`a\;b` finds `a;b`). Every other character is matched as it is (`50%`, `C:\temp`, `(x)`).
  - The **.\*** button on the right makes each term a regular expression (`^ana$;\d{4}`); `;` and `\;` work the same.
  - **Data tab:** searches the whole table on the server, together with the WHERE filter, so it finds rows beyond the first page; Next and Show all bring more matching rows. The search stays on F5, sorting and the WHERE filter, and is cleared when another table is opened. Each search reads the whole table (no index helps); typing again cancels the previous one.
  - **Other lists** (query results, the five Host lists, the Database tab list and the table editor columns): filter the rows shown, without going to the server.
  - It applies half a second after typing, or at once with **Enter**; the **x** on the right clears it. The text is kept per tab; closing the panel clears every filter.
- Favourites (star), groups by object type, columns and sizes in the tree (Tree style options in the tree menu).
- The Host tab shows the databases (Databases), the variables (Variables: session and global side by side, the session value highlighted when it differs), the server status (Status, with per-hour and per-second averages), the processes (Processes: **Del** kills, "EXPLAIN query" in the menu) and the command counters (Command-Statistics). The Database tab shows the objects of the selected database.
- **F5** refreshes the tree node; with the focus on a list in the Host or Database tab, it refreshes only that list. **Shift+F5** does a full refresh including statistics.
- **Auto refresh** (**Ctrl+F5**, or the Refresh button drop-down): reloads the active tab's list every 10 s; "Set interval ..." changes the interval. Useful for watching processes.
- **Find text on server** (**Ctrl+Shift+F**): searches for a text (or an SQL predicate, such as `> NOW()`) in every column of the chosen tables, with filters by column type, wildcards, regex and case. Shows the matching rows per table; **See results** opens a query tab with the SELECTs.
- **Maintenance** (Tools and the tree menu): Check, Analyze, Checksum, Optimize and Repair on the chosen tables and views (the ones selected in the tree or the list come pre-checked), with the options each operation accepts (Quick, Fast, Medium, Extended, Changed, Use FRM file, For Upgrade). The server's result shows per table, errors in red and notes in yellow; Close turns into Cancel while it runs. Optimize and Repair rebuild and lock the table: they ask first, showing the session and the server. In a read-only session only Checksum runs.

## Data tab

- Shows the table focused in the tree in blocks; **Ctrl+Alt+PgDn** (Next) and **Ctrl+Alt+End** (Show all) to read more.
- A large table or a slow server does not freeze the window: choosing something else in the tree, or running a query in the same session, cancels the load in progress (the server stops the query). **Esc** (Cancel running operation) does too. A cancelled Show all keeps the rows that already arrived, and Next and Show all continue from there.
- Sorting by clicking the header, WHERE filter (with history and autocomplete), Quick Filter in the cell menu, local filter, multi-column filter (**F7**).
- The filter panel (**Ctrl+Alt+F**) searches the whole table on the server. Find text (**Ctrl+F**) searches the rows loaded; when it finds nothing there and the table has more, it offers to search the whole table through the filter panel.
- Editing: type in the cell; the row is saved when moving to another row or with **Ctrl+Enter**; **Esc** undoes. **Ctrl+Ins** duplicates without keys, **Ctrl+Del** deletes the selected rows. Insert value ▸ (date/time, GUID, NULL with **Ctrl+Shift+N**, function with **Ctrl+F2**). ENUM, SET, dates, foreign keys and long text have their own editors.
- Each save changes at most one row (`LIMIT 1`) and checks how many rows changed. Without a primary key or unique index, Eunomia uses every column and compares text exactly (a row with `'Ana'` is never mistaken for `'ana'`).
- If someone else changed the row on the server after Eunomia read it, saving asks before overwriting ("Row changed on the server"): OK writes over it, Cancel keeps the edit unsaved (Esc undoes, F5 shows the current row).
- Numbers are typed with a decimal point and no thousands separators (`1234.5`); a value that is not a number in a numeric column is refused with a message, instead of the server converting it silently. For an SQL expression, use **Ctrl+F2**.
- What gets copied, duplicated and exported is always the exact server value: DOUBLE with all digits, BIT in binary (`00001010`), complete binaries, even when the grid shows less.
- Copying: **Ctrl+C**, and "Copy as" in 16 formats; Export grid rows to a file.
- **Selection aggregates** (Data tab and query results): with two or more rows selected (Shift+click, Ctrl+click, Ctrl+A), the right of the status bar shows, for the focused column, **Count** (values that are not NULL) and, for numbers, **Sum**, **Avg**, **Min** and **Max**; for dates, Min and Max. NULL is ignored and text only counts. DECIMAL and integers add up exactly; unsaved edits count with their new value. Beyond 5 million cells only the first ones count ("Count: 5,000,000+ … (first 5,000,000 cells)"). Clicking the aggregates copies them.
- **Large values** (JSON from API responses, logs): the grid shows only the first 1,024 characters of each cell, with ` [...]` at the end; copying, Copy as, exporting and editing always use the whole value.
- **Cell editor** (double click, **Enter** or the "…" button on long text or text with line breaks): word wrap on by default (Wrap long lines), line numbers and highlighting picked in **Syntax** (Text, JSON, XML, HTML, SQL). The syntax comes from the column (JSON columns) or from the value itself; when you change it, it is saved for that table column. **Format** indents JSON, XML or SQL once (the value only changes if you press OK; **Ctrl+Z** undoes it). Lines over 10,000 characters are not highlighted (the status line says so; Format splits them). **Ctrl+Enter** applies, **Esc** cancels.
- **Follow Foreign Key** (cell menu): opens the referenced table in the Data tab, already filtered by the row's key. **Open URL** opens a cell holding an http/https address in the browser.
- **Save BLOB to file** (cell menu and the preview panel): writes the full cell value to a file, even when the grid shows only the beginning. Binary values are written as they are (the suggested name is the column name, with `.png`, `.jpg`, `.gif` or `.bmp` for an image, otherwise `.bin`); text is written as UTF-8 with `.txt`.
- **Image preview** (Grid view options): a panel below the tree with the image (JPEG, GIF, BMP or PNG) of the focused cell in the Data tab or a result, with its size and format; it shrinks the image to fit, never enlarges it. Images over 16 MiB are not shown.
- New rows (**Ins**) appear at the end of the grid (in HeidiSQL they appear after the focused row); after saving and reloading they follow the server's order.
- Very large tables: the Data tab's pages have no query timeout (the load runs until it ends or **Esc** cancels it, and the label shows the time taken), and tables with large rows (BLOBs) are read in smaller pages so the first rows show sooner.
- **Preferences › Grid formatting**: grid font and size, maximum column width, rows per page and maximum rows, and how much memory results may use before going to disk. **Lower the memory limits to fit this computer** (on by default) lowers those limits on computers with less than 8 GB of memory; the page shows what this computer has.

## Query tabs

- **Ctrl+T** opens a new tab, **Ctrl+F4** closes it. Tabs come back after closing the app or after a crash (with the text up to about 2 s before).
- **F9** runs everything, **Ctrl+F9** the selection, **Ctrl+Shift+F9** the statement under the cursor. "Send batch in one go" and "Stop on errors" are in the SQL menu.
- **Query parameters**: a `:name` in the SQL (letters, digits and `_`, starting with a letter or `_`) asks for its value before the run, whether it is everything, the selection or the statement under the cursor. Each value is **Auto** (a number goes as is, anything else as quoted text), **Text** (always quoted: `'007'`) or **Raw SQL** (as typed: `NOW()`, a column); **NULL** sends `NULL`. The values are remembered per tab until the app closes; **Cancel** does not run. Not parameters: `:name` inside strings, backticks and comments, `::`, `:=` (as in `SET @a := 1`), `:1` and a colon right after a word (`lbl:LOOP`). The server gets the query with the values already in it, so the SQL log and the history show them.
- Long queries: editor queries have no query timeout. The status bar shows the time taken; **Esc** or the Stop button cancels the query, and the server stops it too.
- Each tab runs on the tree's session, or on the session it was pinned to ("Pin tab to session" in the tab menu). Cancelling (the red button) stops only this tab's query.
- Autocomplete with **Ctrl+Space** (tables, columns, functions, keywords, variables), Find/Replace with **Ctrl+F**/**Ctrl+R** and **F3**, comment lines, **Ctrl+U**/**Ctrl+L** for upper/lower case, **Alt+↑/↓** to move lines.
- Results in tabs (**Alt+←/→**), with local sorting and filtering. A result from a single table with a key can be edited as in the Data tab.
- An editable result opens the window editor for long values, as in the Data tab.
- **Right click on a result**: Copy, Copy as (16 formats), Paste, Insert value, Save BLOB to file, Grid view options, Open URL, Post/Cancel, Find and Export grid rows. Copy as and Export grid rows use the source table name when the result comes from a single table (otherwise `UnknownTable`, as in HeidiSQL).
- Helpers (on the right): columns, functions, keywords, snippets and history.
- **Explain current query** (Query menu): runs `EXPLAIN` on the statement under the cursor. **Reformat SQL** (**Ctrl+F8**): tidies the selection or the whole text (clauses on their own lines, AND/OR indented), as a single undo step. **F1** opens the server's own help on the word under the cursor (SQL help).
- **Code folding** (Query ▸ Code folding, on by default): the text between a `#region name` line and an `#endregion` line folds through the [+]/[−] margin (`#` starts a comment in MySQL, so the SQL does not change). **Insert region start/end marker** writes the markers on the cursor line and **Fold selection** wraps the chosen lines in an already folded region (one Ctrl+Z undoes it). The margin only appears when the text has regions.
- Files: **Ctrl+O** opens, **Ctrl+S** saves, **F12** saves as, plus a list of the 20 most recent. A file changed outside Eunomia asks whether to reload.

## Table editor and other objects

- Alt+Enter on a table (or Create new ▸ Table): columns, indexes, foreign keys, checks, options and the CREATE/ALTER code before saving. Save applies the ALTER computed from the difference.
- Before saving changes that may lose data (dropping columns, narrowing a type, changing the charset), Eunomia shows the list and asks for confirmation. The ALTER runs in strict mode: a value that does not fit the new type makes the save fail instead of being truncated. If the ALTER fails halfway, the foreign keys that had already been dropped are created again.
- **Views, procedures, functions, triggers and events** open in the Table tab with an editable `CREATE` (instead of HeidiSQL's forms). **Save** replaces the object without letting it disappear: views (and, on MariaDB, also routines, triggers and events) with `CREATE OR REPLACE`; on MySQL, routines are first validated under a temporary name. If the old object still cannot be restored, its code is written to a file in the `recovery` folder (next to the logs) and the error says where. **Create new ▸ View / Stored procedure / Stored function / Trigger / Event** starts from a template.
- **Create new ▸ Table copy** (on a table or view): creates `<name>_copy` (or the name and database you choose) with the checked columns, indexes and foreign keys and, optionally, the data, with an optional WHERE filter; everything runs on the server. The target must be a new table: if the name already exists, the dialog refuses (HeidiSQL offered to drop the existing table; here that is a separate Drop). In a copy within the same database, foreign keys and checks get new names (`<target>_ibfk_1`, `<target>_chk_1`), because those names must be unique in the database.
- Moving to another object in the tree, or closing the window, with unsaved changes asks "Save modified table/view/… ?" (Yes saves, No discards, Cancel stays).
- The column list shows every column as text (data type in colour, **PK**, **UQ** and **IX** next to the number for primary, unique and other indexed columns); clicking a row opens its editors in place, and **Up**/**Down** move to the same cell of the previous or next column. Wide tables open at once.

## Export and import

### Export database as SQL (Tools)

- Choose databases and objects in the dialog's tree (with filters), Drop/Create for databases and tables, the data (No data, Delete + insert, Insert, Insert ignore, Replace) and the Max INSERT size.
- With the Database tab list focused, only the objects selected in it come checked (select some tables there, then click Export database as SQL).
- With **Group objects by type** on in the tree (context menu › Tree style options), the dialog shows the same groups (Tables, Views, Procedures, Functions, Triggers, Events). Checking a group checks its visible objects; a group with nothing visible is dimmed.
- The dialog opens with the tree's **Database filter** and **Table filter** (same syntax: regular expressions, `;` as "or"). Only what the filters show is exported: hidden databases and objects stay out even if they were checked, and checking a database checks only its visible objects. Clear the filters in the dialog to export everything.
- Output: a `.sql` file, a `.zip`, a directory with one file per object, or the clipboard (up to 64 MiB).
- Output **Database** copies straight into another database of the same session; **Server: <session>** (in the session's colour) copies into another saved session (it connects when chosen), into one database or, with **[Same as on source server]**, into databases with the same names (with Create on, they are created). Before running, a confirmation names the target and says what happens to existing tables and rows (Drop, Delete + insert, Replace). The run stops at the first error; statements already run are not undone. An exported database can never be the target on the same server, and a read-only session cannot be a target.
- How it works: the dump is first written to a temporary file in the app's spill folder (constant memory, like a file export) and then run on the target like **Run SQL file**; the file is deleted at the end. With MySQL, views keep the database names that `SHOW CREATE VIEW` writes in them.
- **Consistent snapshot**: everything in one transaction, like `mysqldump --single-transaction`. Without it, tables are exported in parallel.
- Without a consistent snapshot, tables are exported in parallel on the session's job connections (Session Manager › Advanced). While it runs, the status line says how many objects are done and, when an object takes more than 5 s, which one it is waiting for (for instance, a table locked by someone else's `ALTER`). The bytes only count what is already in the file, in the plan's order.
- If the server refuses one of the job connections (connection limit), the export goes on with the others; FEDERATED tables are never read (the remote server may not answer).
- The target database box filters as you type. An export that ends with errors lists the objects that failed.
- The file is written as `.partial` and only gets its final name at the end, after checking its size (for a ZIP, that it opens and holds the whole SQL); a cancel or an error deletes it. A full disk or a lost network share is reported as a file error.

### Run SQL file

- **Run SQL file…** (SQL menu) runs files without opening them in the editor. With **Load** (Ctrl+O), files over 5 MiB ask whether to run them directly.
- Before running, a dialog shows the server and asks for the database (the list filters as you type). If the file selects its own database with `USE`, choose **As in the file** or **Everything in the database above**, which skips the file's `USE` and `CREATE`/`DROP`/`ALTER DATABASE`. The session's current database does not change.
- The file is read in chunks (constant memory) and `DELIMITER` carries over between chunks. While it runs, the tree, the other databases and the Data tab stay usable (the import runs on a job connection of its own).
- On MySQL 8.4 and later, the import connection turns off `restrict_fk_on_non_standard_key`, so dumps from MySQL 8.0 with foreign keys to non-unique keys load.
- The file's statements do not go to the SQL log; the log shows the summary and each error with the statement number and line.
- If it stops on an error (Stop on errors) or is cancelled, **Resume** continues at the statement that failed, after replaying the file's `USE` and `SET` statements so the rest runs in the same database and with the same settings. An import interrupted by a crash shows up on the next start with the option to resume or discard it. If the file changed in the meantime, it does not resume.

### Import CSV file (Tools)

- HeidiSQL defaults: `;` between fields, `"` around them (optional), `"` as escape, `\r\n` at the end of lines, skip 1 line, REPLACE on duplicates.
- **Server parses file contents**: `LOAD DATA LOCAL INFILE` with the data sent by Eunomia (the server does not read files from the computer). MySQL 8 ships with `local_infile` off; in that case either use client mode, or turn it on in the server with `SET GLOBAL local_infile = 1`.
- **Client parses file contents**: Eunomia reads the CSV and sends INSERTs. It handles `""` inside quotes and treats `\N` / `NULL` as NULL.
- Field k of the file goes to the k-th checked column (Up/Down change the order).

## Schema Visualizer

- In the tree menu (database or table): **Show in schema visualizer**. Opens the "Diagram: database" tab.
- Tables with their columns (primary, unique and foreign key, NULL), relations in crow's foot notation (1:N and 1:1).
- Mouse wheel: zoom; drag the background (or space + drag, or the arrow keys): pan; **F** fits everything to the screen, **0** goes back to 100%.
- Click selects, Ctrl+click adds; the selection's relations are highlighted. Dragging moves tables (Snap aligns them to a grid).
- Clicking a foreign key column or a relation centres the referenced table. Double-click opens the Data tab; **Alt+Enter** opens the table editor; the node menu also has Select top 1000 rows and Copy name.
- Search with the Table filter syntax: anything that does not match is dimmed; **Enter** selects the matches.
- **Hide**, **Only selected** and **Show all** choose the visible tables. Databases with more than 300 tables open only the group connected to the chosen table.
- **F5** reloads the schema: positions are kept, new tables appear highlighted and removed ones are counted in the bar. The layout is saved per session and database.
- **Export PNG**: the current view or the whole diagram.
- With "Sync with tree" on, selecting a table in the diagram selects it in the tree and vice versa.

## Differences from HeidiSQL

- **Command palette** (**Ctrl+Shift+P**, or Tools ▸ Command palette): type part of a command's name ("new query", "export", "wrap") and Enter runs it. It only lists the commands that can run at that moment, with their shortcut. HeidiSQL's menus and shortcuts stay the same.
- Nothing blocks the window: queries, exports and imports run on their own connections, with cancel. Cancelling in a tab stops only that tab.
- Tabs, imports and diagram layouts survive a crash.
- Passwords only in the system vault (Credential Manager, Keychain or Secret Service); the SQL log shows `IDENTIFIED BY '***'` instead of the password and the query history does not keep statements with passwords.
- A connection to a remote server without TLS or an SSH tunnel leaves a warning in the SQL log; the server tooltip in the status bar says whether the connection is encrypted ("Encryption").
- Safe edits with any server `sql_mode` (including `NO_BACKSLASH_ESCAPES`), read-only sessions, open-transaction warnings and confirmation before losing data in the table editor.
- SQL export, Run SQL file and CSV import use constant memory; ZIP output is compressed while it is written.
- The CSV import's server mode does not give the server access to files on the computer.
- Schema Visualizer (not in HeidiSQL).
- Views and routines are edited through their `CREATE` (without HeidiSQL's forms); if the new code fails, the old object is restored.
- Find text on server and Maintenance have their own dialogs (in HeidiSQL they are tabs of "Table tools"); Optimize and Repair ask before running.
- Reformat SQL has no online formatters (the SQL never leaves the machine), and there are no links to websites.

## Troubleshooting

- **"Loading local data is disabled"** in the CSV import: see server mode above.
- **The server's SSH key changed**: the connection is refused. If the change was expected (server reinstalled), delete that server's line from the `known_hosts` file in the preferences folder (see "Where data is stored"); on the next connection the new key is shown for confirmation. If you did not expect it, do not connect.
- **"Session … is read-only"**: the session is marked read-only (Session Manager › Advanced).
- **macOS says the app "is damaged" or "can't be opened"**: see the macOS installation notes (Gatekeeper quarantine).
- **Linux: "No system keyring"** on startup: install and unlock GNOME Keyring or KWallet; until then passwords are not saved.
- **Crash**: on the next start, the SQL log says there was a crash and where the report is (`%LOCALAPPDATA%\Eunomia\logs\crash-….json`). The report has no SQL, values, servers or users. Query tabs come back on their own.
- **The window freezes**: the diagnostic log (`diagnostic.jsonl`, in the same folder) records every UI stall longer than 250 ms.
