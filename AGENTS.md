# AGENTS.md

Image Optimizer is a lossless image optimizer for Windows: a WPF app on .NET 10, styled after ImageOptim.

## Layout

- `src/ImageOptimizer.Core`: cross-platform engine (format detection, optimizers, verification).
- `src/ImageOptimizer.App`: the WPF app (Windows only).
- `src/ImageOptimizer.ShellMenu`: the File Explorer menu (a C++ DLL built with CMake).
- `src/ImageOptimizer.Package`: the MSIX manifest and images for the Microsoft Store.
- `tests/`: xUnit tests. `ImageOptimizer.App.Tests` only runs on Windows.
- `scripts/fetch-tools.ps1`: downloads the bundled optimizer binaries into `tools/`.
- `scripts/pack-msix.ps1`: packs a published build into an MSIX package for the Microsoft Store.
- `scripts/screenshot.ps1`: launches the app and saves a screenshot of its window (used by CI).

## Rules

- Never replace an image unless the result is strictly smaller and (for bitmaps) pixel-identical. Otherwise leave the original untouched.
- Keep the main window free of options; settings belong in the Settings panel.
- Text people see lives in `Strings.resx` (English) with translations in `Strings.de.resx`, `Strings.es.resx`, `Strings.fr.resx`, `Strings.it.resx` and `Strings.ja.resx`, in both `src` projects. Add every new string to all of them, and read it through the project's `Strings` class.
- The app version lives only in `Directory.Build.props`. Keep `version` in `package.json` at `0.0.0` and never change it.
- Follow `.editorconfig` (2-space indent) and keep `dotnet format whitespace --verify-no-changes` clean.

## Build and test

```powershell
./scripts/fetch-tools.ps1
dotnet build ImageOptimizer.sln
dotnet test --solution ImageOptimizer.sln
```

## Git

- Squash each pull request to a single commit.
- Use meaningful branch names that describe the change, such as `add-avif-support` or `fix-jpeg-orientation`.
- Pin GitHub Actions to full commit SHAs, with the version in a trailing comment.
- Don't add other comments to workflow files.
- Run `npm i` in workflows with `--no-fund --no-audit`.
- Add CI-only files (such as review workflows and their scripts) to the `paths` exclusions in `build.yml`, so they don't start a Windows build.
- Never reference issues or pull requests from other repositories in commit messages, pull request descriptions or comments.
