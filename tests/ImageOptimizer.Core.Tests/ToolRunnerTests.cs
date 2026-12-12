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
  public void The_default_time_limit_is_generous() =>
      Assert.Equal(ToolRunner.DefaultTimeLimit, new ToolRunner().TimeLimit);
}
