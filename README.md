<div align="center">
  <img src="resources/icon-jj-satin.png" width="80" alt="JoJot" />
  <h1>JoJot</h1>
  <p><strong>Notes that follow your virtual desktops.</strong><br>
  Switch desktops, switch context — your notes are already there.</p>
</div>

---

<!-- Screenshot: Add hero screenshot here -->

## Features

- **Virtual desktop notes** — each virtual desktop gets its own set of notes. Switch desktops and your notes switch with you. No other notepad does this.
- **Tabbed editing** — multiple notes per window. Pin important tabs, drag to reorder, close what you don't need.
- **No save, no naming** — just type. JoJot never asks you to save a file or name a note. Everything is automatic.
- **Auto-save** — everything persists the moment you stop typing. Nothing is ever lost.
- **Super fast, no bloat** — instant startup, minimal footprint. It's a notepad, not a platform.
- **Easy cleanup** — when notes outlive their purpose, cleaning them up takes seconds.

## Download

[Download the latest release](https://github.com/VilemProchazka-KangoGift/jojot/releases) for Windows, Linux or macOS.

## Build from Source

Requires the [.NET 11 SDK](https://dotnet.microsoft.com/download). Run these commands from the repository root.

```bash
dotnet build JoJot/JoJot.slnx
dotnet run --project experiments/JoJot.Avalonia
dotnet test JoJot/JoJot.slnx
```

Development runs use a separate data directory. See the [platform notes](experiments/CROSS_PLATFORM.md) and [release packaging instructions](installer/README.md).

## Architecture

JoJot uses Avalonia on Windows, Linux and macOS. The desktop app and its headless UI tests live in `experiments/JoJot.Avalonia` and `experiments/JoJot.Avalonia.Tests`. Platform adapters handle workspace detection, shortcuts and single-instance messaging.

`experiments/JoJot.Storage` builds the shared models, view models, localized resources and SQLite services under `JoJot/`. The solution includes the app, storage library, benchmarks and all three test suites.

## Contributing

Contributions are welcome. Please open an issue first to discuss what you'd like to change. See [`AGENTS.md`](AGENTS.md) for build commands, architecture, and coding conventions.

## Tech

.NET 11 &middot; Avalonia &middot; SQLite &middot; Serilog &middot; CalVer

---

[MIT License](LICENSE)
