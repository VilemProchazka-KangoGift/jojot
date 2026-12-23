# JoJot shared storage

The project links the production DatabaseCore, four stores, models, clock, observable base, localized strings and source-generated startup snapshot directly from JoJot. The schema, migrations, database worker, write serialization and timestamp behavior therefore remain the production implementation. It targets net11.0 and enables AOT compatibility analysis.

The host must call `AppEnvironment.SetAppDataDirectory(directory)` before preferences or snapshot operations and pass an explicit database path to `DatabaseCore.OpenAsync`. Tests use isolated data directories. The project includes the production Serilog-backed `LogService`.

The tests copy the genuine EF-generated fixture and exercise schema versions 0, 1 and 2, existing data from each store, and note create/update/reopen/delete persistence. They do not establish overall UI or Native AOT publish correctness.
