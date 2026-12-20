namespace ImageOptimizer.Core.Tests;

public class ToolRunnerTests
{
  // A program that's on PATH on every machine, but never in the tools folder.
  private static readonly string OnPath = OperatingSystem.IsWindows() ? "cmd" : "sh";

  [Fact]
  public void Release_builds_only_use_the_bundled_tools()
  {
    var tools = new ToolRunner([Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))], searchPath: false);
    Assert.Null(tools.Locate(OnPath));
  }

  [Fact]
  public void Development_builds_can_use_tools_on_path()
  {
    var tools = new ToolRunner([Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))], searchPath: true);
    Assert.NotNull(tools.Locate(OnPath));
  }

  // A command that runs for half a minute.
  private static readonly string[] SlowCommand = OperatingSystem.IsWindows()
      ? ["/c", "ping", "-n", "30", "127.0.0.1"]
      : ["-c", "sleep 30"];

  [Fact]
  public async Task A_tool_that_runs_past_the_time_limit_is_stopped()
  {
    var tools = new ToolRunner([], searchPath: true, timeLimit: TimeSpan.FromMilliseconds(300));
    var clock = System.Diagnostics.Stopwatch.StartNew();

    var ex = await Assert.ThrowsAsync<ToolTimedOutException>(() => tools.RunAsync(OnPath, SlowCommand, TestContext.Current.CancellationToken));

    Assert.Equal(OnPath, ex.Tool);
    Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), $"took {clock.Elapsed}");
  }

  [Fact]
  public async Task Cancelling_is_not_reported_as_a_time_out()
  {
    var tools = new ToolRunner([], searchPath: true);
    using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
    cancel.CancelAfter(TimeSpan.FromMilliseconds(300));

    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tools.RunAsync(OnPath, SlowCommand, cancel.Token));
  }

  [Fact]
  public async Task A_stopped_tool_has_exited_when_the_run_ends()
  {
    var folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(folder);
    try
    {
      string tool;
      string[] arguments;
      if (OperatingSystem.IsWindows())
      {
        var script = Path.Combine(folder, "hold.ps1");
        File.WriteAllText(script, "Set-Content -Path (Join-Path $PWD 'pid.txt') -Value $PID; Start-Sleep -Seconds 60");
        tool = "powershell";
        arguments = ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script];
      }
      else
      {
        var script = Path.Combine(folder, "hold.sh");
        File.WriteAllText(script, "echo $$ > pid.txt\nexec sleep 60\n");
        tool = "sh";
        arguments = [script];
      }
      var tools = new ToolRunner([], searchPath: true, timeLimit: TimeSpan.FromMinutes(2));
      var pidFile = Path.Combine(folder, "pid.txt");
      using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

      var run = tools.RunAsync(tool, arguments, stop.Token);
      try
      {
        var started = System.Diagnostics.Stopwatch.StartNew();
        while (!run.IsCompleted && !(File.Exists(pidFile) && new FileInfo(pidFile).Length > 0))
        {
          Assert.True(started.Elapsed < TimeSpan.FromMinutes(1), "the tool didn't start within a minute");
          await Task.Delay(100, TestContext.Current.CancellationToken);
        }
      }
      finally
      {
        stop.Cancel();
        await Task.WhenAny(run);
      }
      await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);

      var id = int.Parse(File.ReadAllText(pidFile).Trim(), System.Globalization.CultureInfo.InvariantCulture);
      Assert.False(IsRunning(id), "the tool was still running after the run ended");
    }
    finally
    {
      ImageOptimizerEngine.TryDeleteDirectory(folder);
    }
  }

  private static bool IsRunning(int id)
  {
    try
    {
      using var process = System.Diagnostics.Process.GetProcessById(id);
      return !process.HasExited;
    }
    catch (ArgumentException)
    {
      return false;
    }
  }

  [Fact]
  public void The_default_time_limit_is_generous() =>
      Assert.Equal(ToolRunner.DefaultTimeLimit, new ToolRunner().TimeLimit);

  [Fact]
  public void Tools_start_in_the_folder_of_their_files_and_get_only_the_file_names()
  {
    var folder = Path.Combine(Path.GetTempPath(), "Łukasz 画像", "work");

    var (arguments, start) = ToolRunner.RelativeToCommonFolder(
        ["-copy", "icc", "-outfile", Path.Combine(folder, "baseline.jpg"), Path.Combine(folder, "input.jpg")]);

    Assert.Equal(folder, start);
    Assert.Equal(new[] { "-copy", "icc", "-outfile", "baseline.jpg", "input.jpg" }, arguments);
  }

  [Fact]
  public void Paths_in_different_folders_are_passed_in_full()
  {
    string[] given = ["-o", Path.Combine(Path.GetTempPath(), "a", "out.png"), Path.Combine(Path.GetTempPath(), "b", "in.png")];

    var (arguments, start) = ToolRunner.RelativeToCommonFolder(given);

    Assert.Null(start);
    Assert.Equal(given, arguments);
  }

  [Fact]
  public void A_file_name_that_looks_like_an_option_is_passed_in_full()
  {
    string[] given = [Path.Combine(Path.GetTempPath(), "-o.png")];

    var (arguments, start) = ToolRunner.RelativeToCommonFolder(given);

    Assert.Null(start);
    Assert.Equal(given, arguments);
  }
}
