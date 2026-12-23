---
name: release
description: Bump version, publish self-contained build, and compile Inno Setup installer. Invoke explicitly with /release -- do not trigger this on your own judgment.
---

**Argument:** <version>. Skills receive it as prose rather than a substituted
token, so read it from the invocation itself.
<objective>
Build a release of JoJot: bump the version in csproj and installer script, run `dotnet publish`, and compile the Inno Setup installer to produce the Setup.exe.
</objective>

<process>
## 1. Determine version

If `the argument you were invoked with (the text after /release)` is provided, use it as the new version (expected format: `YYYY.M.N`, e.g. `2026.3.2`).

If no argument is provided, read the current version from `experiments/JoJot.Avalonia/JoJot.Avalonia.csproj` and ask the user what the new version should be.

## 2. Bump version in both files

Update `<Version>` in **`experiments/JoJot.Avalonia/JoJot.Avalonia.csproj`**. The SDK derives the assembly and file versions from it.

Update **`installer/jojot.iss`**:
- `AppVersion=` → new version
- `AppVerName=JoJot ` → new version
- Update both output filenames, preserving the `-Windows-arm64-Setup` and `-Setup` suffixes
- Comment line with output path → update to match

## 3. Publish the application

Run from the repo root:

```
dotnet publish experiments/JoJot.Avalonia -c Release -r win-x64 --self-contained -p:PublishAot=true -p:JoJotProduction=true -o .local/release/win-x64
```

Use a fresh output directory for each release. For other requested architectures or platforms follow `installer/README.md`.

If the build fails, stop and report the error.

## 4. Compile the installer

Run the Inno Setup compiler:

```
& "$env:LOCALAPPDATA/Programs/Inno Setup 6/ISCC.exe" "/DPublishDir=$PWD/.local/release/win-x64" installer/jojot.iss
```

The output will be at `installer/output/JoJot-{version}-Setup.exe`.

If ISCC.exe is not found at that path, search for it and report to the user.

## 5. Report results

Show:
- Version: old → new
- Setup exe path and file size
- Any warnings from the build
</process>
