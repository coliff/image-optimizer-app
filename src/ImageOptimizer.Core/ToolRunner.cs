using System.Diagnostics;
using System.Globalization;

namespace ImageOptimizer.Core;

public sealed class ToolNotFoundException(string tool)
    : Exception(Strings.ToolMissing(tool))
{
  public string Tool { get; } = tool;
}

/// <summary>
/// A bundled tool stopped with an error. <see cref="Exception.Message"/> is a plain, translated explanation for
/// people; <see cref="Detail"/> has the tool's own (English) output, for bug reports.
/// </summary>
public sealed class ToolFailedException(string tool, int exitCode, string output)
    : Exception(Strings.ToolFailed)
{
  public string Tool { get; } = tool;
  public int ExitCode { get; } = exitCode;
  public string Output { get; } = output;
  public string Detail => $"{Tool} (exit code {ExitCode}): {Output}".Trim().TrimEnd(':');
}

/// <summary>A bundled tool ran for longer than <see cref="ToolRunner.TimeLimit"/> and was stopped.</summary>
public sealed class ToolTimedOutException(string tool, TimeSpan timeLimit)
    : Exception(Strings.ToolTimedOut)
{
  public string Tool { get; } = tool;
  public TimeSpan TimeLimit { get; } = timeLimit;
  public string Detail => string.Create(CultureInfo.InvariantCulture, $"{Tool} was stopped after {TimeLimit.TotalSeconds:0} seconds");
}

public interface IToolRunner
{
  Task RunAsync(string tool, IReadOnlyList<string> arguments, CancellationToken cancellationToken);
}

/// <summary>Finds and runs the bundled command-line optimizers.</summary>
public sealed class ToolRunner : IToolRunner
{
  private readonly IReadOnlyList<string> _searchDirectories;
  private readonly bool _searchPath;

  /// <summary>
  /// How long one run of a tool may take before it's stopped. A tool that hangs (or Maximum compression's zopfli on a
  /// huge image) would otherwise hold one of the few workers forever. This is far longer than any normal run takes.
  /// </summary>
  public static readonly TimeSpan DefaultTimeLimit = TimeSpan.FromMinutes(15);

  public TimeSpan TimeLimit { get; }

  /// <param name="searchDirectories">Folders holding the bundled tools; <see cref="DefaultSearchDirectories"/> when null.</param>
  /// <param name="searchPath">
  /// Also look on PATH when a tool isn't in those folders. Only debug builds do this by default, so development builds
  /// work with locally installed tools. A release build only ever runs the tools it ships with, never an unknown copy
  /// of the same name that happens to be on PATH.
  /// </param>
  /// <param name="timeLimit">How long one run may take; <see cref="DefaultTimeLimit"/> when null.</param>
  public ToolRunner(IEnumerable<string>? searchDirectories = null, bool? searchPath = null, TimeSpan? timeLimit = null)
  {
    _searchDirectories = (searchDirectories ?? DefaultSearchDirectories()).ToList();
    _searchPath = searchPath ?? IsDebugBuild;
    TimeLimit = timeLimit ?? DefaultTimeLimit;
  }

#if DEBUG
  private const bool IsDebugBuild = true;
#else
  private const bool IsDebugBuild = false;
#endif

  public static IEnumerable<string> DefaultSearchDirectories()
  {
    var overrideDir = Environment.GetEnvironmentVariable("IMAGEOPTIMIZER_TOOLS");
    if (!string.IsNullOrEmpty(overrideDir))
      yield return overrideDir;
    yield return Path.Combine(AppContext.BaseDirectory, "tools");
  }

  // Tools that ship with their own DLLs live in a subfolder, so their DLLs can't clash with other tools' DLLs
  // (libjxl and libjpeg-turbo both have a jpeg62.dll).
  private static readonly Dictionary<string, string> Subfolders = new(StringComparer.OrdinalIgnoreCase)
  {
    ["cjxl"] = "jxl",
    ["djxl"] = "jxl",
  };

  public string? Locate(string tool) => LocateFile(OperatingSystem.IsWindows() ? tool + ".exe" : tool);

  /// <summary>Finds a bundled file (a tool or a script) in the tools folders, then (in debug builds) on PATH.</summary>
  public string? LocateFile(string fileName)
  {
    Subfolders.TryGetValue(Path.GetFileNameWithoutExtension(fileName), out var subfolder);
    foreach (var dir in _searchDirectories)
    {
      var candidate = Path.Combine(dir, subfolder ?? "", fileName);
      if (File.Exists(candidate))
        return candidate;
    }

    if (!_searchPath)
      return null;

    // Fall back to PATH so development builds work with locally installed tools.
    var path = Environment.GetEnvironmentVariable("PATH") ?? "";
    foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
    {
      var candidate = Path.Combine(dir, fileName);
      if (File.Exists(candidate))
        return candidate;
    }
    return null;
  }

  public async Task RunAsync(string tool, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
  {
    var executable = Locate(tool) ?? throw new ToolNotFoundException(tool);
    var (relativeArguments, folder) = RelativeToCommonFolder(arguments);
    var startInfo = new ProcessStartInfo(executable)
    {
      UseShellExecute = false,
      CreateNoWindow = true,
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      WorkingDirectory = folder ?? Path.GetDirectoryName(executable)!,
    };
    foreach (var argument in relativeArguments)
      startInfo.ArgumentList.Add(argument);

    using var process = new Process { StartInfo = startInfo };
    process.Start();
    // Closing the app mid-batch (or a crash) ends the tool too, rather than leaving it running in the background.
    ChildProcessJob.Shared?.TryAdd(process);
    try
    {
      // Keep the desktop responsive while large batches are crunching.
      process.PriorityClass = ProcessPriorityClass.BelowNormal;
    }
    catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or PlatformNotSupportedException)
    {
    }

    var stdout = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
    var stderr = process.StandardError.ReadToEndAsync(CancellationToken.None);
    using var timeLimit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    timeLimit.CancelAfter(TimeLimit);
    try
    {
      await process.WaitForExitAsync(timeLimit.Token).ConfigureAwait(false);
    }
    catch (OperationCanceledException)
    {
      await StopAsync(process).ConfigureAwait(false);
      if (cancellationToken.IsCancellationRequested)
        throw;
      throw new ToolTimedOutException(tool, TimeLimit);
    }

    var output = (await stderr.ConfigureAwait(false)) + (await stdout.ConfigureAwait(false));
    if (process.ExitCode != 0)
      throw new ToolFailedException(tool, process.ExitCode, FirstLine(output));
  }

  /// <summary>How long a stopped tool gets to finish closing before the run gives up waiting for it.</summary>
  internal static readonly TimeSpan StopWait = TimeSpan.FromSeconds(5);

  /// <summary>
  /// Ends a tool and waits for it to be gone. Windows ends a process in the background, so until it has, the tool can
  /// still hold its files open, and the work folder it was writing to couldn't be removed straight afterwards. That
  /// left a full-size copy of the image in the temporary folder for at least a day after a tool was stopped.
  /// </summary>
  private static async Task StopAsync(Process process)
  {
    try
    {
      process.Kill(entireProcessTree: true);
    }
    catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException)
    {
      // It ended on its own in the meantime, or Windows is already ending it.
    }
    using var wait = new CancellationTokenSource(StopWait);
    try
    {
      await process.WaitForExitAsync(wait.Token).ConfigureAwait(false);
    }
    catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException)
    {
    }
  }

  /// <summary>
  /// The arguments with each full path replaced by its file name, and the folder they're all in, for the tool to start
  /// in. jpegtran, gifsicle, avifenc and avifdec open files with the C runtime's ANSI functions, so they can't open a
  /// path with letters outside the Windows code page, such as a user name in another alphabet in the temporary
  /// folder's path. The file names the optimizers choose are plain ASCII. Unchanged when the paths are in different
  /// folders, or a file name could be mistaken for an option.
  /// </summary>
  internal static (IReadOnlyList<string> Arguments, string? Folder) RelativeToCommonFolder(IReadOnlyList<string> arguments)
  {
    string? folder = null;
    foreach (var argument in arguments)
    {
      if (!Path.IsPathFullyQualified(argument))
        continue;
      var parent = Path.GetDirectoryName(argument);
      var name = Path.GetFileName(argument);
      if (string.IsNullOrEmpty(parent) || name.Length == 0 || name.StartsWith('-') ||
          (folder is not null && !string.Equals(folder, parent, StringComparison.Ordinal)))
        return (arguments, null);
      folder = parent;
    }
    if (folder is null)
      return (arguments, null);
    return (arguments.Select(argument => Path.IsPathFullyQualified(argument) ? Path.GetFileName(argument) : argument).ToList(), folder);
  }

  private static string FirstLine(string text)
  {
    var trimmed = text.Trim();
    var newline = trimmed.IndexOfAny(['\r', '\n']);
    return newline < 0 ? trimmed : trimmed[..newline];
  }
}
