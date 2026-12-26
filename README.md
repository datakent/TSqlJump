# TSqlJump

An SSMS 22 extension for working with database objects without leaving the editor: open a table in the designer, open the script of a view, procedure, function or trigger, find an object in Object Explorer, and look at related tables side by side on a data diagram.

![T-SQL editor context menu](docs/images/context-menu.png)

## Commands

| Shortcut         | Command                       | What it does                                                                 |
| ---------------- | ----------------------------- | ---------------------------------------------------------------------------- |
| `Ctrl+F12`       | **Design / Modify**           | Opens a table in the designer, any other object as a script in a new query   |
| `Shift+F12`      | **Locate in Object Explorer** | Selects the object in Object Explorer                                        |
| `Ctrl+Shift+F12` | **Quick Object Search**       | Finds an object by name                                                      |
| `F12`            | **Insert Template**           | Inserts a T-SQL snippet                                                      |
| `Ctrl+Shift+D`   | **Data Diagram**              | Shows related tables and their data on a diagram                             |

The first two work on the object name under the cursor and are also in the editor's right-click menu. The others are in the **Tools** menu.

Supported objects: tables, views, stored procedures, functions (scalar, table-valued, inline) and triggers.

The table designer and Locate need the server to be connected in Object Explorer.

## Quick Object Search

Type part of a name; the list filters as you type. The options next to the search box limit it to tables, procedures, functions or views.

| Key                                | Action                                        |
| ---------------------------------- | --------------------------------------------- |
| `↑` / `↓`                          | Move through the results                      |
| `F8`, `Ctrl+Enter` or double-click | Design / Modify                               |
| `F9` or `Enter`                    | Locate in Object Explorer                     |
| `F5`                               | Open `SELECT * FROM` the table in a new query |
| `Esc`                              | Clear the search box, then close              |

![Quick Object Search](docs/images/quick-object-search.png)

## Data Diagram

Opens in its own tab. Each table on the diagram is a grid with its data. Selecting a row in one table filters the tables linked to it.

![Data Diagram](docs/images/data-diagram.png)

- Add tables from the list on the left. Foreign keys are drawn automatically.
- Type a filter, or right-click a column or cell to filter and sort.
- Tables that reference themselves can be shown as a tree.
- Link tables that have no foreign key with **1..2** (click two columns) or **New relation...**. These links exist only on the diagram, not in the database.
- **Paste SQL...** adds the tables and joins of a query. The query is not run.
- Tables are read-only until you click the padlock. Changes are written to the database only when you save them. Rows cannot be added or deleted.
- Right-click a table's title, or its row in the list, for **Locate in Object Explorer** and **Design**.
- A diagram can be saved as a `.tsqldiagram` file. It contains no connection details and no table data, but it does contain your filter texts.

## Templates

`F12` opens the template list.

![Insert Template](docs/images/tools-menu.png)

Templates are stored in `%LocalAppData%\TSqlJump\Templates.toml`. The link at the bottom of the window opens the file.

```toml
[[snippet]]
name = "Select Query"
shortName = "sf"
shortcut = "F12"
tsql = """
SELECT * FROM """

[[snippet]]
name = "Delete Where"
shortName = "dw"
shortcut = "F9"
tsql = """
DELETE FROM 
WHERE """
```

## Installation

Close SSMS and double-click `TSqlJump.vsix`, or run:

```powershell
& "C:\Program Files\Microsoft SQL Server Management Studio 22\Release\Common7\IDE\VSIXInstaller.exe" "TSqlJump.vsix"
```

To uninstall:

```powershell
& "C:\Program Files\Microsoft SQL Server Management Studio 22\Release\Common7\IDE\VSIXInstaller.exe" /uninstall:TSqlJump.0bf60e5c-56a0-4e73-b80b-1538cd279d71
```

## Building from source

Needs Windows, the .NET 10 SDK and SSMS 22 installed in its default folder (the project references its assemblies).

```bash
git clone https://github.com/datakent/TSqlJump.git
cd TSqlJump
dotnet build TSqlJump/TSqlJump.csproj -c Release -p:DeployExtension=false
```

The extension is created as `TSqlJump/bin/Release/net472/TSqlJump.vsix`.

## License

MIT © 2026 datakent

Pull requests are welcome. For larger changes, please open an issue first.
