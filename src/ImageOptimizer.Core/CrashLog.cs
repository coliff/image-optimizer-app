using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;

namespace ImageOptimizer.Core;

/// <summary>
/// Notes down errors nothing else handled, so a crash can be looked into later. It's a plain text file on this PC
/// that's never sent anywhere; people can attach it to a bug report.
/// </summary>
public static class CrashLog
{
  /// <summary>
  /// <c>%LocalAppData%\ImageOptimizer\crash.log</c>. The Microsoft Store version keeps it inside its package folder;
  /// that real path is used, so the one shown to people is where they'll find the file in File Explorer.
  /// </summary>
  public static string DefaultPath
  {
    get
    {
      var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
      var family = PackageFamilyName();
      return family is null
          ? Path.Combine(local, "ImageOptimizer", "crash.log")
          : Path.Combine(local, "Packages", family, "LocalCache", "Local", "ImageOptimizer", "crash.log");
    }
  }

  /// <summary>The app's package family name when it runs as the Microsoft Store (MSIX) version; otherwise null.</summary>
  private static string? PackageFamilyName()
  {
    if (!OperatingSystem.IsWindows())
      return null;
    try
    {
      var length = 0;
      // APPMODEL_ERROR_NO_PACKAGE (15700) when the app isn't packaged; ERROR_INSUFFICIENT_BUFFER (122) with the length.
      if (GetCurrentPackageFamilyName(ref length, null) != 122)
        return null;
      var buffer = new char[length];
      return GetCurrentPackageFamilyName(ref length, buffer) == 0 ? new string(buffer, 0, Math.Max(0, length - 1)) : null;
    }
    catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
    {
      return null;
    }
  }

  [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
  private static extern int GetCurrentPackageFamilyName(ref int packageFamilyNameLength, [Out] char[]? packageFamilyName);

  /// <summary>Once the log is this large it's renamed to crash.old.log and a new one is started, so it can't keep growing.</summary>
  internal const long MaxSize = 256 * 1024;

  private static readonly Lock Gate = new();

  /// <summary>Adds an entry for <paramref name="exception"/>. False if it couldn't be written; it never throws.</summary>
  /// <param name="source">Where it came from, such as "UI thread".</param>
  public static bool TryWrite(Exception exception, string source, string? path = null)
  {
    path ??= DefaultPath;
    try
    {
      var entry = string.Create(CultureInfo.InvariantCulture,
          $"""
          ==== {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} UTC, {source}
          Version {AppVersion}, {RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}, {RuntimeInformation.FrameworkDescription}
          {exception}


          """);
      lock (Gate)
      {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var log = new FileInfo(path);
        if (log.Exists && log.Length > MaxSize)
          File.Move(path, Path.ChangeExtension(path, ".old.log"), overwrite: true);
        File.AppendAllText(path, entry);
      }
      return true;
    }
    catch (Exception)
    {
      // Writing the log must never cause a second crash.
      return false;
    }
  }

  private static string AppVersion =>
      (Assembly.GetEntryAssembly() ?? typeof(CrashLog).Assembly)
          .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "unknown";
}
