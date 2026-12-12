using ImageOptimizer.Core;

namespace ImageOptimizer.App;

public static class Program
{
  [STAThread]
  public static void Main(string[] args)
  {
    // Errors on other threads that nothing handled. Windows closes the app after these, so they're only noted down.
    AppDomain.CurrentDomain.UnhandledException += (_, e) =>
    {
      if (e.ExceptionObject is Exception ex)
        CrashLog.TryWrite(ex, "background thread");
    };
    // A failed task that nothing waited for doesn't close the app, but it's noted down because it's still a bug.
    TaskScheduler.UnobservedTaskException += (_, e) =>
    {
      CrashLog.TryWrite(e.Exception, "unobserved task");
      e.SetObserved();
    };

    // Opening the app again (or Explorer's menu splitting a huge selection) starts more copies, so all but the
    // first pass their files on and exit.
    using var instance = new SingleInstance();
    if (instance.IsFirst)
      instance.Listen();
    else if (instance.TrySend(args, TimeSpan.FromSeconds(5)))
      return;

    var app = new App(instance.IsFirst ? instance : null);
    app.InitializeComponent();
    app.Run();
  }
}
