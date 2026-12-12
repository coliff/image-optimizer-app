using System.Globalization;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Threading;
using ImageOptimizer.Core;

namespace ImageOptimizer.App;

public partial class App : Application
{
  private readonly SingleInstance? _instance;

  /// <param name="instance">Receives files from later launches, or null if another copy already has that job.</param>
  public App(SingleInstance? instance = null)
  {
    _instance = instance;
    DispatcherUnhandledException += OnUnhandledException;
  }

  private bool _crashed;

  /// <summary>
  /// An error in the window that nothing else handled. It's noted down in the crash log and explained, then the app
  /// closes the normal way, so running optimizers are stopped and their temporary files removed. Originals are only
  /// replaced in one final step, so every image is either optimized or exactly as it was.
  /// </summary>
  private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
  {
    e.Handled = true;
    if (_crashed)
      return;
    _crashed = true;

    var path = CrashLog.DefaultPath;
    var message = CrashLog.TryWrite(e.Exception, "UI thread", path) ? Strings.CrashMessage(path) : Strings.CrashMessageNoLog;
    try
    {
      MessageBox.Show(message, "Image Optimizer Plus", MessageBoxButton.OK, MessageBoxImage.Error);
    }
    catch (Exception)
    {
      // Too broken to show a message; still close.
    }
    Shutdown(1);
  }

  protected override void OnStartup(StartupEventArgs e)
  {
    // The text follows the Windows display language (see Strings). Telling WPF the language too makes it
    // pick that language's fonts and character forms, such as Japanese kanji rather than Chinese ones.
    FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement),
        new FrameworkPropertyMetadata(XmlLanguage.GetLanguage(CultureInfo.CurrentUICulture.IetfLanguageTag)));

    base.OnStartup(e);
    ThemeManager.Initialize(this);

    var engine = ImageOptimizerEngine.CreateDefault(new ToolRunner(), new WpfPixelVerifier());
    // Clears out temporary files and staging copies left by a crash, on the side so the window opens straight away.
    _ = Task.Run(() => engine.CleanUpLeftovers(TimeSpan.FromDays(1)));
    var viewModel = new MainViewModel(engine, OptimizerSettings.Load(OptimizerSettings.DefaultPath));
    var window = new MainWindow(viewModel);
    MainWindow = window;
    window.Show();

    // Files passed on the command line (e.g. dropped onto the .exe or a shortcut) start right away.
    if (e.Args.Length > 0)
      _ = viewModel.AddAsync(e.Args);

    // Files opened from Explorer's right-click menu (or the app opened again) arrive from the other copies,
    // including any that arrived while the window was opening.
    _instance?.OnReceived(paths => Dispatcher.BeginInvoke(() =>
    {
      if (paths.Length > 0)
        _ = viewModel.AddAsync(paths);
      window.BringToFront();
    }));
  }
}
