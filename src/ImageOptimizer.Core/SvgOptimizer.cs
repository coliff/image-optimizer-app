using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jint;
using Jint.Native;
using Jint.Constraints;
using Jint.Runtime;

namespace ImageOptimizer.Core;

/// <summary>
/// SVG: SVGO's own browser build (svgo.browser.js, fetched with the other tools) running in the embedded
/// Jint JavaScript engine, so no Node.js install is needed.
/// </summary>
public sealed class SvgOptimizer(Func<string?> locateScript) : IFormatOptimizer
{
  public const string ScriptName = "svgo.browser.js";

  private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true);

  // Jint engines aren't thread-safe and loading SVGO takes a moment, so share one engine and take turns.
  private readonly SemaphoreSlim _gate = new(1, 1);
  private Engine? _engine;
  private JsValue? _optimize;

  public ImageFormat Format => ImageFormat.Svg;

  public async Task<CandidateSet> CreateCandidatesAsync(OptimizationContext context, CancellationToken cancellationToken)
  {
    // SVGO keeps the whole document in memory as JavaScript objects, many times the size of the file, inside the
    // app's own process. Files this large are drawings or maps that are rarely worth it, and could run the PC low on memory.
    if (new FileInfo(context.InputPath).Length > MaxFileSize)
      return CandidateSet.Skip(Strings.SvgTooLarge);
    // The result is always written as UTF-8, so text in any other encoding would come out garbled.
    var bytes = await File.ReadAllBytesAsync(context.InputPath, cancellationToken).ConfigureAwait(false);
    string input;
    try
    {
      input = StrictUtf8.GetString(bytes.AsSpan(bytes.AsSpan().StartsWith(StrictUtf8.Preamble) ? StrictUtf8.Preamble.Length : 0));
    }
    catch (DecoderFallbackException)
    {
      return CandidateSet.Skip(Strings.SvgNotUtf8);
    }
    var keepStylesheet = HasRulesThatCannotBeInlined(input);
    var ids = Ids(input);

    string? output;
    await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
    try
    {
      output = await RunWithLargeStackAsync(() => Optimize(input, BuildConfig(context.Settings, keepStylesheet), cancellationToken)).ConfigureAwait(false);
      // SVGO removes parts that nothing in the file shows or uses, such as the symbols of an icon sprite or a hidden
      // layer, but a web page can still show them through their id (icons.svg#home). Then it goes again without that.
      if (output is not null && !ids.IsSubsetOf(Ids(output)))
        output = await RunWithLargeStackAsync(() => Optimize(input, BuildConfig(context.Settings, keepStylesheet, keepUnusedParts: true), cancellationToken)).ConfigureAwait(false);
    }
    finally
    {
      _gate.Release();
    }

    if (output is null)
      return CandidateSet.Skip(Strings.SvgTooDeep);
    if (!ids.IsSubsetOf(Ids(output)))
      return CandidateSet.Skip(Strings.SvgWouldLoseIds);
    if (!output.Contains("<svg", StringComparison.Ordinal))
      throw new ToolFailedException("svgo", 1, "SVGO returned something that isn't an SVG");

    var candidate = context.WorkFile("svgo.svg");
    await File.WriteAllTextAsync(candidate, output, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), cancellationToken).ConfigureAwait(false);
    return new CandidateSet([new Candidate(candidate)]);
  }

  /// <param name="keepStylesheet">
  /// Leaves the style sheet as it is rather than moving its rules onto the elements (see <see cref="HasRulesThatCannotBeInlined"/>).
  /// </param>
  /// <param name="keepUnusedParts">Keeps hidden parts, and parts nothing in the file uses, which can have ids other files point at.</param>
  internal static string BuildConfig(OptimizerSettings settings, bool keepStylesheet = false, bool keepUnusedParts = false)
  {
    // cleanupIds renames and removes ids that nothing inside the file points at, but web pages often do: sprite
    // references like icons.svg#home, CSS and scripts that target an id, and #fragment links.
    var overrides = new Dictionary<string, bool> { ["cleanupIds"] = false };
    if (keepStylesheet)
      overrides["inlineStyles"] = false;
    if (keepUnusedParts)
    {
      overrides["removeHiddenElems"] = false;
      overrides["removeEmptyContainers"] = false;
    }
    if (!settings.StripMetadata)
    {
      overrides["removeComments"] = false;
      overrides["removeMetadata"] = false;
      overrides["removeEditorsNSData"] = false;
    }

    return JsonSerializer.Serialize(new
    {
      multipass = settings.MaximumCompression,
      plugins = new object[] { new { name = "preset-default", @params = new { overrides } } },
    });
  }

  // NonBacktracking keeps these linear, so a huge file with an unclosed <style or comment can't take hours.
  private const RegexOptions Patterns = RegexOptions.Singleline | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
  private static readonly Regex StyleElement = new(@"<style\b([^>]*)>(.*?)</style\s*>", Patterns | RegexOptions.IgnoreCase);
  private static readonly Regex MediaAttribute = new(@"\smedia\s*=", Patterns | RegexOptions.IgnoreCase);
  private static readonly Regex CssComment = new(@"/\*.*?\*/", Patterns);
  private static readonly Regex XmlComment = new(@"<!--.*?-->", Patterns);
  private static readonly Regex IdAttribute = new(@"<([^\s/>!?]+)[^>]*?\sid\s*=\s*(?:""([^""]*)""|'([^']*)')", Patterns);

  /// <summary>
  /// True when a style sheet has rules that only apply some of the time, such as dark mode (<c>@media
  /// (prefers-color-scheme: dark)</c>) or <c>:hover</c>. SVGO moves the other rules onto the elements as style
  /// attributes, and those then win over the rules left behind, so a dark mode icon would stay dark.
  /// </summary>
  internal static bool HasRulesThatCannotBeInlined(string svg)
  {
    foreach (Match style in StyleElement.Matches(svg))
    {
      // <style media="(prefers-color-scheme: dark)"> makes the whole sheet conditional.
      if (MediaAttribute.IsMatch(style.Groups[1].Value))
        return true;
      var css = CssComment.Replace(style.Groups[2].Value.Replace("<![CDATA[", "", StringComparison.Ordinal).Replace("]]>", "", StringComparison.Ordinal), "");
      var start = 0;
      for (var i = 0; i < css.Length; i++)
      {
        if (css[i] is '}' or ';')
        {
          start = i + 1;
          continue;
        }
        if (css[i] != '{')
          continue;
        // What comes before a block is a selector, or an at-rule such as @media.
        var prelude = css[start..i].Trim();
        if (prelude.Contains(':') || (prelude.StartsWith('@') && !prelude.StartsWith("@font-face", StringComparison.OrdinalIgnoreCase) &&
            !prelude.StartsWith("@keyframes", StringComparison.OrdinalIgnoreCase)))
          return true;
        start = i + 1;
      }
    }
    return false;
  }

  /// <summary>
  /// The ids in an SVG that other files may point at. SVGO is set up never to rename them, so each one should still be
  /// there afterwards. Ids in comments, and on metadata and editor data (such as Inkscape's sodipodi:namedview) that
  /// removing metadata takes out, don't count.
  /// </summary>
  internal static HashSet<string> Ids(string svg) =>
      IdAttribute.Matches(XmlComment.Replace(svg, ""))
          .Where(m => !m.Groups[1].Value.Contains(':') && !MetadataElements.Contains(m.Groups[1].Value))
          .Select(m => m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value)
          .ToHashSet(StringComparer.Ordinal);

  private static readonly HashSet<string> MetadataElements = new(StringComparer.Ordinal) { "metadata", "title", "desc" };

  // SVGO walks the document recursively, and each level of JavaScript recursion takes a lot of .NET stack in
  // Jint. A stack overflow can't be caught and would close the app, so SVGO runs on a thread with a large stack
  // and Jint stops it long before that stack runs out. SVGs nested that deeply are left untouched.
  private const int StackSize = 256 * 1024 * 1024;
  private const int MaxRecursion = 10_000;

  /// <summary>Larger SVGs are left untouched (see <see cref="CreateCandidatesAsync"/>).</summary>
  internal long MaxFileSize { get; init; } = 32L * 1024 * 1024;

  /// <summary>
  /// How long SVGO may work on one file before it's stopped, the same as the other optimizers. SVGO is much slower in
  /// Jint than in Node.js: an SVG with a few thousand shapes can take minutes, so this can't be much shorter.
  /// </summary>
  internal TimeSpan TimeLimit { get; set; } = ToolRunner.DefaultTimeLimit;

  private static Task<string?> RunWithLargeStackAsync(Func<string?> work)
  {
    var result = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
    var thread = new Thread(() =>
    {
      try
      {
        result.SetResult(work());
      }
      catch (Exception ex)
      {
        result.SetException(ex);
      }
    }, StackSize)
    {
      IsBackground = true,
      Name = "SVGO",
    };
    thread.Start();
    return result.Task;
  }

  /// <summary>Returns the optimized SVG, or null when it's nested too deeply for SVGO.</summary>
  private string? Optimize(string input, string config, CancellationToken cancellationToken)
  {
    using var timeLimit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    try
    {
      if (_engine is null || _optimize is null)
      {
        var script = locateScript() ?? throw new ToolNotFoundException("svgo");
        var engine = new Engine(options => options
            .LimitRecursion(MaxRecursion)
            // A placeholder token that can be cancelled, so Jint adds the check that each run's token replaces.
            .CancellationToken(new CancellationTokenSource().Token));
        engine.Modules.Add("svgo", File.ReadAllText(script));
        _optimize = engine.Modules.Import("svgo").Get("optimize");
        _engine = engine;
      }

      // Lets closing the app, or the time limit, stop a large SVG part way through, like the other optimizers.
      // The clock starts once SVGO is loaded, so loading it the first time doesn't count against the file.
      timeLimit.CancelAfter(TimeLimit);
      _engine.Constraints.Find<CancellationConstraint>()?.Reset(timeLimit.Token);
      var options = _engine.Evaluate($"({config})");
      return _engine.Invoke(_optimize, input, options).AsObject().Get("data").AsString();
    }
    catch (RecursionDepthOverflowException)
    {
      return null;
    }
    catch (ExecutionCanceledException)
    {
      // A run stopped part way may leave SVGO's state half changed, so the next file starts with a fresh engine.
      _engine = null;
      _optimize = null;
      if (cancellationToken.IsCancellationRequested)
        throw new OperationCanceledException(cancellationToken);
      throw new ToolTimedOutException("svgo", TimeLimit);
    }
    catch (JintException ex)
    {
      throw new ToolFailedException("svgo", 1, ex.Message);
    }
  }
}
