# Image Optimizer Plus for Windows

[![Build](https://github.com/coliff/image-optimizer-app/actions/workflows/build.yml/badge.svg)](https://github.com/coliff/image-optimizer-app/actions/workflows/build.yml)
[![Lint](https://github.com/coliff/image-optimizer-app/actions/workflows/lint.yml/badge.svg)](https://github.com/coliff/image-optimizer-app/actions/workflows/lint.yml)
[![Version](https://img.shields.io/github/v/release/coliff/image-optimizer-app?label=version)](https://github.com/coliff/image-optimizer-app/releases/latest)
[![Microsoft Store](https://img.shields.io/badge/Microsoft_Store-Get_it-0078D4?logo=microsoftstore&logoColor=white)](https://apps.microsoft.com/detail/9pg9rcdcgp9x)
[![OpenSSF Scorecard](https://api.scorecard.dev/projects/github.com/coliff/image-optimizer-app/badge)](https://scorecard.dev/viewer/?uri=github.com/coliff/image-optimizer-app)
[![License: MIT](https://img.shields.io/github/license/coliff/image-optimizer-app)](LICENSE)

A lightweight, fast, lossless image optimizer for Windows, inspired by [ImageOptim](https://imageoptim.com/) on the Mac.

Drop AVIF, GIF, ICO, JPEG, JPEG XL, PNG, SVG and WebP files (or whole folders) onto the window. Each file is optimized and
**replaced in place**. There's nothing to configure: the defaults are safe, and a small Settings panel
(gear button) is there if you want it.

You can also right-click images or folders in File Explorer and choose **Optimize with Image Optimizer**, or copy them
in File Explorer and press Ctrl+V in the app.
Selecting many files at once opens them all in one window.

Click the File, Size or Savings header to sort the list (click again to reverse it).
The app follows the Windows light or dark app mode automatically, and uses your High Contrast colors when a contrast theme is on.
It's in English, French, German, Italian, Japanese and Spanish, and follows the Windows display language.

| Light                                                       | Dark                                                      |
| ----------------------------------------------------------- | --------------------------------------------------------- |
| ![Image Optimizer in light mode](docs/screenshot-light.png) | ![Image Optimizer in dark mode](docs/screenshot-dark.png) |

## How it stays lossless and safe

1. The original is copied to a private temporary folder; the optimizers only ever see that copy.
2. The format's optimizer writes one or more candidates (for JPEG, both baseline and progressive).
3. Candidates that aren't **strictly smaller** than the original are thrown away.
4. The smallest candidate is decoded and compared **pixel by pixel** with the original
   (Windows imaging for PNG/JPEG, `dwebp` for WebP, `avifdec` for AVIF, `djxl` for JPEG XL, each PNG image inside an icon, and every frame of a GIF as browsers
   draw it, along with its timing and loop count). Any difference and it's discarded. If the original
   can't be decoded for this check, the file is left untouched rather than trusted.
5. If the file changed on disk in the meantime, nothing is written.
6. Only then is the original swapped for the candidate in a single `File.Replace` step.

If anything fails along the way, the original file is left exactly as it was. An optimizer that runs for
more than 15 minutes on one file is stopped, and that file is left as it was.

| Format  | Tool                                                                          | What it does                                                                                                                                                                                                                                                  |
| ------- | ----------------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| AVIF    | `avifenc` / `avifdec` from [libavif](https://github.com/AOMediaCodec/libavif) | Lossless AVIFs are re-encoded losslessly at a higher effort (typically a few percent smaller). Lossy AVIFs are left untouched.                                                                                                                                |
| GIF     | [Gifsicle](https://www.lcdf.org/gifsicle/)                                    | `-O3` lossless frame and LZW optimization. Removing metadata also drops other programs' data, such as XMP, unless the GIF has a color profile.                                                                                                                |
| ICO     | [oxipng](https://github.com/oxipng/oxipng)                                    | Icons (`.ico`) and cursors (`.cur`): each PNG image inside is recompressed losslessly, keeping its color type and bit depth so Windows can still read it. BMP images are kept exactly.                                                                        |
| JPEG    | `jpegtran` from [libjpeg-turbo](https://libjpeg-turbo.org/)                   | Optimized Huffman tables and progressive encoding, without touching the image data.                                                                                                                                                                           |
| JPEG XL | `cjxl` / `djxl` from [libjxl](https://github.com/libjxl/libjxl)               | Lossless JPEG XLs are re-encoded losslessly at a higher effort (typically a few percent smaller). Recompressed JPEGs are rebuilt and recompressed, and still turn back into the exact original JPEG. Lossy, animated and rotated JPEG XLs are left untouched. |
| PNG     | [oxipng](https://github.com/oxipng/oxipng)                                    | Lossless filter, bit depth, palette and deflate optimization. Animated PNGs are left untouched.                                                                                                                                                               |
| SVG     | [SVGO](https://github.com/svg/svgo)                                           | SVGO's default preset, run in the built-in [Jint](https://github.com/sebastienros/jint) engine (no Node.js needed). SVGs are text, so they aren't pixel-compared.                                                                                             |
| WebP    | `cwebp` / `webpmux` from [libwebp](https://developers.google.com/speed/webp)  | Lossless WebPs are re-encoded losslessly. Lossy WebPs are never re-encoded, only stripped of metadata.                                                                                                                                                        |

By default metadata (EXIF, comments, camera info, GPS location) is removed, but color profiles and
orientation are always kept so images look exactly the same. A photo that's turned by its EXIF data keeps
only its orientation tag.

## Settings

- Formats to optimize (AVIF, GIF, ICO, JPEG, JPEG XL, PNG, SVG, WebP)
- Remove metadata (on by default)
- Maximum compression: Zopfli for PNG, maximum effort for WebP, AVIF and JPEG XL, multipass SVGO (off by default; much slower)
- Use progressive JPEG when it's smaller (on by default)
- Keep each file's original "Date modified" (on by default)
- Ignore `node_modules` folders when adding a folder (on by default)
- Skip OneDrive and other cloud files that are online-only (off by default)
- Add "Optimize with Image Optimizer" to File Explorer's right-click menu (on by default)

Settings are stored in
`%LocalAppData%\Packages\1915coliff.ImageOptimizerPlus_yk8d2007an6n6\LocalCache\Roaming\ImageOptimizer\settings.json`.
Windows keeps a Store app's `%AppData%` inside its package folder, so the file is removed when the app is uninstalled.

If the app ever runs into a problem it can't recover from, it saves the details to
`%LocalAppData%\Packages\1915coliff.ImageOptimizerPlus_yk8d2007an6n6\LocalCache\Local\ImageOptimizer\crash.log`
before it closes. The file stays on your PC; attach it to a bug report to help track the problem down.

## Install

Get it from the [Microsoft Store](https://apps.microsoft.com/detail/9pg9rcdcgp9x). The Store keeps it up to date, and
uninstalling it from Windows Settings > Apps removes everything, including the File Explorer entry.

Requires Windows 10 (version 2004 or later) or Windows 11, x64.

If you installed an earlier version with `ImageOptimizer-win-Setup.exe`, uninstall that from Windows Settings > Apps
too. It no longer receives updates.

### If your antivirus blocks it

The app rewrites many image files in quick succession and runs bundled command-line tools, which some antivirus
behavior checks mistake for ransomware. If yours blocks or closes it, report the false positive to the vendor
(for Trend Micro, [submit the file for analysis](https://helpcenter.trendlife.com/en-us/article/tmka-14388); on a work
PC, ask your IT team).

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md) for how to build, test and release the app.

## License

Image Optimizer is released under the [MIT License](LICENSE). The bundled tools keep their own
licenses; see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
