# Contributing

## Building

```powershell
./scripts/fetch-tools.ps1          # downloads the pinned optimizer binaries into ./tools
dotnet build ImageOptimizer.sln
dotnet test --solution ImageOptimizer.sln
dotnet publish src/ImageOptimizer.App -c Release -r win-x64 --self-contained true -o publish
./scripts/pack-msix.ps1 -Version 1.2.3 -Register  # optional: packs and installs it (needs Developer Mode)
```

Every pull request and every push to `main` is built and tested on Windows by GitHub Actions (changes to only
the docs site or Markdown files skip it), and the ready-to-run app and its Store package
are attached to the workflow run as the `ImageOptimizer-win-x64` and `ImageOptimizer-msix` artifacts.

The File Explorer entry (`src/ImageOptimizer.ShellMenu`) is a small C++ COM DLL that only works inside the
MSIX package; `pack-msix.ps1` builds it with CMake and Visual Studio's C++ tools.

The engine (`src/ImageOptimizer.Core`) is cross-platform, so its tests also run on Linux or macOS
with `oxipng`, `jpegtran`, `cwebp`/`dwebp`/`webpmux`, `avifenc`/`avifdec`, `cjxl`/`djxl` and `gifsicle` on the `PATH`.
Only Debug builds look for tools on the `PATH`; Release builds only use the bundled `tools` folder (or
`IMAGEOPTIMIZER_TOOLS`), so run the tests in Debug or point `IMAGEOPTIMIZER_TOOLS` at your tools.

The tests include [FsCheck](https://github.com/fscheck/FsCheck) property tests (`PropertyTests.cs`) that fuzz the
engine with random and damaged images, checking that nothing crashes and that a file is only ever replaced by a
smaller, verified copy.

## Releasing

Bump `<Version>` in `Directory.Build.props`, then open **Actions > Publish > Run workflow**. It uses that version
(or the one you type in), tags the commit `vX.Y.Z`, builds and tests it, packs the Microsoft Store package
(`ImageOptimizer-X.Y.Z-x64.msix`, made by `scripts/pack-msix.ps1`) and attaches it to a GitHub Release.
Pushing a `vX.Y.Z` tag yourself does the same.

Finally it submits the `.msix` to the Microsoft Store with the
[Microsoft Store Developer CLI](https://github.com/microsoft/msstore-cli) (`msstore publish`), replacing the
previous package. The Store signs it, and once it passes certification everyone's copy updates itself.

The submission needs four repository secrets from Partner Center: `PARTNER_CENTER_TENANT_ID`,
`PARTNER_CENTER_SELLER_ID`, `PARTNER_CENTER_CLIENT_ID` and `PARTNER_CENTER_CLIENT_SECRET`. If any is missing, the
workflow skips that step with a warning, and you can upload the release's `.msix` in
[Partner Center](https://partner.microsoft.com/dashboard/apps-and-games/overview) yourself.

To submit an existing release again without rebuilding it, open **Actions > Submit to the Microsoft Store > Run
workflow** and type its tag, like `v1.0.2`.
