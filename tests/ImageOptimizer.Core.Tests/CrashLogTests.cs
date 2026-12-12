namespace ImageOptimizer.Core.Tests;

public class CrashLogTests : IDisposable
{
  private readonly TestFiles _files = new();

  public void Dispose() => _files.Dispose();

  private static Exception Thrown()
  {
    try
    {
      throw new InvalidOperationException("Something broke");
    }
    catch (InvalidOperationException ex)
    {
      return ex;
    }
  }

  [Fact]
  public void Notes_down_the_error_and_where_it_happened()
  {
    var path = Path.Combine(_files.Directory, "logs", "crash.log");

    Assert.True(CrashLog.TryWrite(Thrown(), "UI thread", path));
    Assert.True(CrashLog.TryWrite(new IOException("Second"), "background thread", path));

    var text = File.ReadAllText(path);
    Assert.Contains("UI thread", text);
    Assert.Contains("InvalidOperationException: Something broke", text);
    Assert.Contains(nameof(Thrown), text);
    Assert.Contains("background thread", text);
    Assert.Contains("Second", text);
  }

  [Fact]
  public void Starts_a_new_log_once_it_gets_large()
  {
    var path = Path.Combine(_files.Directory, "crash.log");
    File.WriteAllText(path, new string('x', (int)CrashLog.MaxSize + 1));

    Assert.True(CrashLog.TryWrite(Thrown(), "UI thread", path));

    Assert.True(new FileInfo(path).Length < CrashLog.MaxSize);
    Assert.True(File.Exists(Path.Combine(_files.Directory, "crash.old.log")));
  }

  [Fact]
  public void Never_throws_when_the_log_cannot_be_written()
  {
    // A folder is in the way of the file.
    var path = Path.Combine(_files.Directory, "crash.log");
    Directory.CreateDirectory(path);

    Assert.False(CrashLog.TryWrite(Thrown(), "UI thread", path));
  }
}
