# AGENTS.md

JoJot is a C# desktop notepad built with Avalonia and .NET 11. The only application project is `experiments/JoJot.Avalonia`. The directory and namespace retain their original names for packaging and compatibility. Historical WPF comparisons use tagged source exports.

## Build and test

Run from the repository root with the .NET 11 SDK.

```bash
dotnet build JoJot/JoJot.slnx
dotnet run --project experiments/JoJot.Avalonia
dotnet test JoJot/JoJot.slnx
dotnet clean JoJot/JoJot.slnx
```

- `experiments/JoJot.Avalonia.Tests` exercises real controls with Avalonia Headless and isolated SQLite data. Use `MainWindowTests.WindowFixture`, await `window.Ready` and wait for observable completion of asynchronous actions.
- `JoJot.Tests` covers the shared models, view models and services. `experiments/JoJot.Storage.Tests` covers database compatibility with historical fixtures. Preserve `JoJot.Tests/Fixtures` and keep database tests serialized within each process.
- Keep automated checks off the interactive desktop. For isolated runtime checks pass `--data-dir` pointing to a fresh, disposable folder. Never use installed notes, session databases or their sidecars for tests.
- See [platform guidance](experiments/CROSS_PLATFORM.md) and [package commands](installer/README.md). Production Windows builds require `-p:JoJotProduction=true`. Keep the existing app identity, data directory and compatibility locks during upgrades.
- CalVer uses `YYYY.M.Count`, resetting the count each month. Update `Version` in `experiments/JoJot.Avalonia/JoJot.Avalonia.csproj` and the matching version, names and output filenames in `installer/jojot.iss`. Use the release skill only on explicit request.

## Application

- `Program.cs` contains the entry point and `ExperimentApp`. `ExperimentOptions` selects production or isolated data paths. Platform services in `Platform/` handle IPC, desktop sessions, notifications, window placement and global shortcuts. Keep platform-specific code behind its existing runtime checks.
- `MainWindow.axaml` defines the sidebar, editor and toolbar. Its partial classes group actions by feature. Use `RunActionAsync` to coordinate busy state, error reporting, control updates and list refresh. Flush pending edits before switching notes. Action callbacks should capture the intended note rather than a recycled row or a stale index.
- `MainWindowViewModel.Tabs` is the current desktop's full ordered collection. `FilteredTabs` derives the visible rows. Guard structural changes with `_refreshing` and restore selection through `RefreshNoteList`. Keep pin zones, selection and sort order consistent across reloads. Preserve explicit file saves separately from database autosave.
- Theme brushes are in `JoJotColors.axaml`. Use dynamic resources and shared selectors in `JoJotStyles.axaml`. Prefer vector icons for consistent alignment across platforms. Check hover, selection and disabled states in light and dark themes.
- Keep `JoJot/Resources/Strings.resx` (English), `Strings.cs.resx` (Czech) and the public typed accessors in `Strings.Designer.cs` synchronized. `PanelLanguage` selects the culture and the Czech one, few and other plural forms. Preserve resource names and Czech satellite packaging for Native AOT.

## Shared code and storage

`experiments/JoJot.Storage/JoJot.Storage.csproj` links the sources under `JoJot/Models`, `Services`, `ViewModels` and `Resources`. Add new shared files to that project. Keep nullable checks enabled, use sealed types where appropriate, and use structured Serilog message templates.

SQLite stores notes, sessions, preferences and pending moves. The Windows production database is `%LocalAppData%\JoJot\jojot.db`. Preserve the following invariants.

- Route public store entry points through `DatabaseCore.RunOnDbThreadAsync` to private core methods. SQLite async calls can run synchronously. Keep work on the FIFO database worker, serialize writes with the existing lock, snapshot inputs before queueing and use parameterized SQL. Return to the Avalonia UI thread for control updates.
- Keep WAL, foreign key enforcement, clean-shutdown checks and corruption handling intact. Update `SchemaSql`, bump `CurrentSchemaVersion` and add a version-guarded migration in `RunPendingMigrationsCoreAsync` for schema changes. Test fresh and upgraded databases.
- The desktop index matches `ORDER BY pinned DESC, sort_order`. Use set-based updates for multi-row changes and avoid reading note content just to change metadata.

## Workstation disk cleanup

For low disk space or a storage audit, read the installed ai-infra `knowledge/infra/workstation-storage.md` under **Disk cleanup triage**. Inspect `.local` Avalonia preview, profiling and copied source builds, including nested `bin` and `obj`. Separate generated outputs from session databases, note content, migration fixtures, baseline traces, SDKs and release packages. Check local changes and nested worktrees first. Preserve unique symbols, configuration and source copies. Verify protected files and compare Git status before and after.
