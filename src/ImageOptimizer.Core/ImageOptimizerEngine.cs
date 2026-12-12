namespace ImageOptimizer.Core;

public enum OptimizationStatus
{
  /// <summary>A smaller, pixel-identical file replaced the original.</summary>
  Optimized,
  /// <summary>Nothing smaller was found; the original is untouched.</summary>
  AlreadyOptimized,
  /// <summary>The file was deliberately left alone (unsupported, disabled in settings, animated, ...).</summary>
  Skipped,
  /// <summary>Something went wrong; the original is untouched.</summary>
  Failed,
}

/// <param name="Message">Why the file was skipped or failed, in words for people.</param>
/// <param name="Detail">Technical detail behind a failure (a tool's own output), when there is any.</param>
public sealed record OptimizationResult(
    OptimizationStatus Status,
    ImageFormat Format,
    long OriginalSize,
    long FinalSize,
    string? Message = null,
    string? Detail = null)
{
  public long BytesSaved => OriginalSize - FinalSize;
  public double SavingsRatio => OriginalSize > 0 ? (double)BytesSaved / OriginalSize : 0;
}

/// <summary>
/// Optimizes one file at a time. The original is only ever touched in a single final step, and only when
/// a verified candidate is strictly smaller; in every other case the file on disk is left exactly as it was.
/// </summary>
public sealed class ImageOptimizerEngine
{
  private readonly Dictionary<ImageFormat, IFormatOptimizer> _optimizers;
  private readonly IPixelVerifier _verifier;
  private readonly string _workRoot;

  // Maximum compression runs several encoders with every core each for AVIF and JPEG XL (and JPEG XL encodes large
  // images in one piece), so a few large photos at once could use most of the PC's memory. Those take turns.
  private readonly SemaphoreSlim _heavyGate = new(1, 1);

  public ImageOptimizerEngine(IEnumerable<IFormatOptimizer> optimizers, IPixelVerifier verifier, string? workRoot = null)
  {
    _optimizers = optimizers.ToDictionary(o => o.Format);
    _verifier = verifier;
    _workRoot = workRoot ?? Path.Combine(Path.GetTempPath(), "ImageOptimizer");
  }

  public static ImageOptimizerEngine CreateDefault(IToolRunner tools, params IPixelVerifier[] extraVerifiers) =>
      new(
          [
            new PngOptimizer(tools),
            new JpegOptimizer(tools),
            new WebPOptimizer(tools),
            new AvifOptimizer(tools),
            new JxlOptimizer(tools),
            new GifOptimizer(tools),
            new IcoOptimizer(tools),
            new SvgOptimizer(() => (tools as ToolRunner)?.LocateFile(SvgOptimizer.ScriptName)),
          ],
          new CompositeVerifier([.. extraVerifiers, new WebPPixelVerifier(tools), new AvifPixelVerifier(tools), new JxlPixelVerifier(tools), new GifPixelVerifier()]));

  public async Task<OptimizationResult> OptimizeAsync(string path, OptimizerSettings settings, CancellationToken cancellationToken = default)
  {
    FileInfo original;
    ImageFormat format;
    try
    {
      original = new FileInfo(path);
      if (!original.Exists)
        return new(OptimizationStatus.Failed, ImageFormat.Unknown, 0, 0, Strings.FileNotFound);
      format = await RetryWhileLockedAsync(() => ImageFormats.Detect(path), cancellationToken).ConfigureAwait(false);
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
      return new(OptimizationStatus.Failed, ImageFormat.Unknown, 0, 0, ex.Message);
    }

    var originalSize = original.Length;
    var originalWriteTime = original.LastWriteTimeUtc;
    OptimizationResult Result(OptimizationStatus status, string? message = null, long? finalSize = null, string? detail = null) =>
        new(status, format, originalSize, finalSize ?? originalSize, message, detail);

    if (format == ImageFormat.Unknown || !_optimizers.TryGetValue(format, out var optimizer))
      return Result(OptimizationStatus.Skipped, Strings.NotAnImage);
    if (!settings.IsEnabled(format))
      return Result(OptimizationStatus.Skipped, Strings.FormatTurnedOff(format));
    if (originalSize == 0)
      return Result(OptimizationStatus.Skipped, Strings.FileEmpty);

    var workDirectory = Path.Combine(_workRoot, Guid.NewGuid().ToString("N"));
    string? staging = null;
    string? pendingRecord = null;
    var swapStarted = false;
    try
    {
      Directory.CreateDirectory(workDirectory);

      // Tools only ever read a private copy, so a misbehaving tool can't damage the original.
      var input = Path.Combine(workDirectory, "input" + ExtensionFor(format));
      await RetryWhileLockedAsync(() => File.Copy(path, input, overwrite: true), cancellationToken).ConfigureAwait(false);
      // The copy takes the original's attributes, and Windows won't delete a folder that holds a read-only file.
      File.SetAttributes(input, FileAttributes.Normal);

      CandidateSet set;
      var heavy = IsHeavy(format, settings);
      if (heavy)
        await _heavyGate.WaitAsync(cancellationToken).ConfigureAwait(false);
      try
      {
        set = await optimizer.CreateCandidatesAsync(new OptimizationContext(input, workDirectory, settings), cancellationToken).ConfigureAwait(false);
      }
      finally
      {
        if (heavy)
          _heavyGate.Release();
      }
      if (set.SkipReason is not null)
        return Result(OptimizationStatus.Skipped, set.SkipReason);

      var ordered = set.Candidates
          .Select(c => (Candidate: c, Size: SizeOf(c.Path)))
          .Where(c => c.Size > 0 && c.Size < originalSize)
          .OrderBy(c => c.Size)
          .ToList();

      Candidate? winner = null;
      var rejected = false;
      var unverified = false;
      foreach (var (candidate, _) in ordered)
      {
        if (!candidate.PixelDataUntouched)
        {
          var check = await _verifier.VerifyAsync(format, input, candidate.Path, workDirectory, cancellationToken).ConfigureAwait(false);
          if (check == VerificationResult.Different)
          {
            rejected = true;
            continue;
          }
          // Nothing could compare the pixels (no checker for the format, or Windows can't read the original), so
          // there's no proof the image still looks the same. It's never put in place unchecked.
          if (check == VerificationResult.NotSupported && !MayReplaceUnchecked(format))
          {
            unverified = true;
            continue;
          }
        }
        winner = candidate;
        break;
      }

      if (winner is null)
      {
        if (rejected)
          return Result(OptimizationStatus.Failed, Strings.PixelsDiffer);
        return unverified
            ? Result(OptimizationStatus.Skipped, Strings.CouldNotVerify)
            : Result(OptimizationStatus.AlreadyOptimized);
      }

      cancellationToken.ThrowIfCancellationRequested();

      // Don't clobber edits someone made to the file while we were working on it.
      original.Refresh();
      if (!original.Exists || original.Length != originalSize || original.LastWriteTimeUtc != originalWriteTime)
        return Result(OptimizationStatus.Failed, Strings.FileChanged);

      // Stage next to the original so the final swap is a same-volume replace, not a copy.
      staging = StagingPath(original);
      // Noted down first, so a staging copy left by a crash or a kill from Task Manager can be found and removed.
      pendingRecord = RecordPending(staging);
      File.Copy(winner.Path, staging);
      // From here on the staging copy is complete, so it may be the one to keep if the swap is cut short.
      MarkReady(pendingRecord, staging);
      swapStarted = true;
      await SwapAsync(staging, path, cancellationToken).ConfigureAwait(false);
      staging = null;

      // The smaller file is in place now, so nothing after this may report the file as failed. Antivirus,
      // OneDrive or Explorer's thumbnailer often open a file the moment it changes, which can make these throw.
      if (settings.PreserveModifiedDate)
        TryRestoreModifiedDate(path, originalWriteTime);
      return Result(OptimizationStatus.Optimized, finalSize: TrySizeOf(path) ?? SizeOf(winner.Path));
    }
    catch (OperationCanceledException)
    {
      throw;
    }
    catch (ToolNotFoundException ex)
    {
      return Result(OptimizationStatus.Failed, ex.Message);
    }
    catch (ToolTimedOutException ex)
    {
      return Result(OptimizationStatus.Failed, ex.Message, detail: ex.Detail);
    }
    catch (ToolFailedException ex)
    {
      return Result(OptimizationStatus.Failed, ex.Message, detail: ex.Detail);
    }
    catch (UnauthorizedAccessException)
    {
      return Result(OptimizationStatus.Failed, Strings.CannotWrite);
    }
    catch (IOException ex)
    {
      return Result(OptimizationStatus.Failed, ex.Message);
    }
    finally
    {
      // Keep the note while a staging copy that couldn't be dealt with is still there, so a later start handles it.
      if (staging is null || TryDiscardStaging(staging, path, mayRestore: swapStarted))
        TryDelete(pendingRecord);
      TryDeleteDirectory(workDirectory);
    }
  }

  /// <summary>
  /// Deletes a work folder and everything in it. Windows refuses to delete a folder that holds a read-only file, so
  /// if that's what stopped it, the files are made writable and it tries once more. False if it's still there.
  /// </summary>
  internal static bool TryDeleteDirectory(string folder)
  {
    for (var attempt = 0; ; attempt++)
    {
      try
      {
        if (Directory.Exists(folder))
          Directory.Delete(folder, recursive: true);
        return true;
      }
      catch (UnauthorizedAccessException) when (attempt == 0 && TryClearReadOnly(folder))
      {
      }
      catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
      {
        return false;
      }
    }
  }

  private static bool TryClearReadOnly(string folder)
  {
    var cleared = false;
    try
    {
      foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
      {
        if ((file.Attributes & FileAttributes.ReadOnly) == 0)
          continue;
        file.Attributes &= ~FileAttributes.ReadOnly;
        cleared = true;
      }
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
    }
    return cleared;
  }

  /// <summary>
  /// How long to wait before each new try when another program has the file open. OneDrive, antivirus and Explorer's
  /// thumbnailer often open a file for a moment, so a short wait is usually enough.
  /// </summary>
  internal static readonly TimeSpan[] LockedRetryDelays = [TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(750)];

  private static Task RetryWhileLockedAsync(Action action, CancellationToken cancellationToken) =>
      RetryWhileLockedAsync<object?>(() =>
      {
        action();
        return null;
      }, cancellationToken);

  /// <summary>Runs <paramref name="action"/>, trying again a couple of times while another program has the file open.</summary>
  internal static async Task<T> RetryWhileLockedAsync<T>(Func<T> action, CancellationToken cancellationToken)
  {
    for (var attempt = 0; ; attempt++)
    {
      try
      {
        return action();
      }
      catch (IOException ex) when (attempt < LockedRetryDelays.Length && IsLocked(ex))
      {
        await Task.Delay(LockedRetryDelays[attempt], cancellationToken).ConfigureAwait(false);
      }
    }
  }

  /// <summary>True when the file is open in another program, rather than missing, read-only or broken.</summary>
  internal static bool IsLocked(IOException ex) => (uint)ex.HResult >> 16 == 0x8007 && (ex.HResult & 0xFFFF) switch
  {
    32 => true,    // ERROR_SHARING_VIOLATION
    33 => true,    // ERROR_LOCK_VIOLATION
    1175 => true,  // ERROR_UNABLE_TO_REMOVE_REPLACED: File.Replace couldn't replace the original, which is unchanged
    _ => false,
  };

  /// <summary>
  /// Puts the staging copy in place of the original. Windows can stop part way, after the original is already gone
  /// but before the staging copy has taken its name (antivirus scanning the new copy can cause this). The staging
  /// copy is then the only copy left, so the swap is finished by moving it into place rather than giving up.
  /// </summary>
  internal static async Task SwapAsync(string staging, string path, CancellationToken cancellationToken)
  {
    try
    {
      await RetryWhileLockedAsync(() => File.Replace(staging, path, destinationBackupFileName: null, ignoreMetadataErrors: true),
          cancellationToken).ConfigureAwait(false);
    }
    catch (IOException ex) when (IsSwapCutShort(ex) && !File.Exists(path) && File.Exists(staging))
    {
      await RetryWhileLockedAsync(() => File.Move(staging, path, overwrite: false), CancellationToken.None).ConfigureAwait(false);
    }
  }

  /// <summary>True when File.Replace stopped after it had already removed or renamed the original.</summary>
  internal static bool IsSwapCutShort(IOException ex) => (uint)ex.HResult >> 16 == 0x8007 && (ex.HResult & 0xFFFF) switch
  {
    1176 => true,  // ERROR_UNABLE_TO_MOVE_REPLACEMENT: the original is gone, the replacement keeps its own name
    1177 => true,  // ERROR_UNABLE_TO_MOVE_REPLACEMENT_2: the original was moved aside, the replacement keeps its own name
    _ => false,
  };

  /// <summary>
  /// Removes a staging copy that's no longer needed. If the original image is missing after a swap was started, the
  /// staging copy is the only copy of the image left, so it's moved into the original's place instead of deleted.
  /// It never replaces a file that's there. False while the staging copy is still there.
  /// </summary>
  internal static bool TryDiscardStaging(string staging, string original, bool mayRestore)
  {
    try
    {
      if (!File.Exists(staging))
        return true;
      if (mayRestore && !File.Exists(original))
        File.Move(staging, original, overwrite: false);
      else
        File.Delete(staging);
      return true;
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
      return false;
    }
  }

  /// <summary>The image a staging copy was made for: <c>photo.imageoptimizer-1a2b3c4d.jpg</c> belongs to <c>photo.jpg</c>.</summary>
  internal static string? OriginalPathFor(string staging)
  {
    var name = Path.GetFileNameWithoutExtension(staging);
    var marker = name.LastIndexOf(StagingMarker, StringComparison.OrdinalIgnoreCase);
    if (marker <= 0 || name.Length != marker + StagingMarker.Length + StagingIdLength)
      return null;
    return Path.Combine(Path.GetDirectoryName(staging)!, name[..marker] + Path.GetExtension(staging));
  }

  private const string StagingMarker = ".imageoptimizer-";
  private const int StagingIdLength = 8;
  // Written on the note's second line once the staging copy is complete, so only a whole copy is ever put back.
  private const string ReadyMarker = "ready";
  private const string PendingFolder = "pending";

  /// <summary>
  /// True for formats with no pixels to compare. SVG is text that SVGO rewrites, so there's nothing to decode; every
  /// bitmap format must be shown to decode to exactly the same pixels before it replaces the original.
  /// </summary>
  internal static bool MayReplaceUnchecked(ImageFormat format) => format == ImageFormat.Svg;

  /// <summary>True when a file takes a lot of memory and every core, so only one of them runs at a time.</summary>
  internal static bool IsHeavy(ImageFormat format, OptimizerSettings settings) =>
      settings.MaximumCompression && format is ImageFormat.Avif or ImageFormat.JpegXl;

  private static void MarkReady(string? record, string staging)
  {
    if (record is null)
      return;
    try
    {
      File.WriteAllText(record, staging + "\n" + ReadyMarker);
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
      // Without the mark a later start only ever deletes the copy, as before.
    }
  }

  private string? RecordPending(string staging)
  {
    try
    {
      var folder = Path.Combine(_workRoot, PendingFolder);
      Directory.CreateDirectory(folder);
      var record = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".txt");
      File.WriteAllText(record, staging);
      return record;
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
      // Only the clean-up after a crash needs it; the file can still be optimized without it.
      return null;
    }
  }

  /// <summary>
  /// Removes what a crash or a kill from Task Manager left behind: work folders in the temporary folder older than
  /// <paramref name="minimumAge"/>, and staging copies next to images more than an hour old (a swap takes seconds).
  /// Newer ones are kept, because another copy of the app (in another sign-in session) may be using them right now.
  /// </summary>
  public void CleanUpLeftovers(TimeSpan minimumAge)
  {
    var now = DateTime.UtcNow;
    var cutoff = now - minimumAge;
    var stagingCutoff = now - TimeSpan.FromTicks(Math.Min(minimumAge.Ticks, TimeSpan.FromHours(1).Ticks));
    try
    {
      if (!Directory.Exists(_workRoot))
        return;

      var pending = Path.Combine(_workRoot, PendingFolder);
      if (Directory.Exists(pending))
      {
        foreach (var record in Directory.EnumerateFiles(pending, "*.txt"))
        {
          if (File.GetLastWriteTimeUtc(record) > stagingCutoff)
            continue;
          var (staging, ready) = ReadRecord(record);
          // Only ever a staging copy, never an image of the user's, whatever the note says.
          var original = staging is not null && IsStagingFile(staging) && Path.IsPathFullyQualified(staging)
              ? OriginalPathFor(staging)
              : null;
          // A swap that was cut short (the app closed or crashed in the middle of it) can leave the staging copy as
          // the only copy of the image. A complete one is put back in the original's place rather than deleted.
          if (original is null || TryDiscardStaging(staging!, original, mayRestore: ready))
            TryDelete(record);
        }
      }

      foreach (var folder in Directory.EnumerateDirectories(_workRoot))
      {
        if (Path.GetFileName(folder) == PendingFolder || Directory.GetLastWriteTimeUtc(folder) > cutoff)
          continue;
        // Earlier versions left the copy of every read-only image behind, because its folder couldn't be deleted.
        TryDeleteDirectory(folder);
      }
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
    }
  }

  /// <summary>The staging copy a note is about, and whether that copy was complete.</summary>
  private static (string? Staging, bool Ready) ReadRecord(string record)
  {
    try
    {
      var lines = File.ReadAllText(record).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
      return lines.Length == 0 ? (null, false) : (lines[0], lines.Length > 1 && lines[1] == ReadyMarker);
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
      return (null, false);
    }
  }

  /// <summary>
  /// A name like <c>photo.imageoptimizer-1a2b3c4d.jpg</c>, keeping the image's own extension. Antivirus ransomware
  /// checks flag programs that write unreadable files with a new extension tacked onto the original's name
  /// (<c>photo.jpg.&lt;id&gt;.tmp</c>) and then remove the original, which is what the old staging name looked like.
  /// </summary>
  internal static string StagingPath(FileInfo original) =>
      Path.Combine(
          original.DirectoryName!,
          $"{Path.GetFileNameWithoutExtension(original.Name)}{StagingMarker}{Guid.NewGuid().ToString("N")[..StagingIdLength]}{original.Extension}");

  /// <summary>True for a staging copy left behind if the app was closed mid-swap, so it isn't optimized as an image.</summary>
  public static bool IsStagingFile(string path) =>
      Path.GetFileNameWithoutExtension(path).Contains(StagingMarker, StringComparison.OrdinalIgnoreCase);

  private static long SizeOf(string path)
  {
    var info = new FileInfo(path);
    return info.Exists ? info.Length : 0;
  }

  /// <summary>Puts back the original "date modified", or leaves the new one if the file can't be changed right now.</summary>
  internal static bool TryRestoreModifiedDate(string path, DateTime lastWriteTimeUtc)
  {
    try
    {
      File.SetLastWriteTimeUtc(path, lastWriteTimeUtc);
      return true;
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
      return false;
    }
  }

  private static long? TrySizeOf(string path)
  {
    try
    {
      return new FileInfo(path).Length;
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
      return null;
    }
  }

  private static void TryDelete(string? path)
  {
    if (path is null)
      return;
    try
    {
      File.Delete(path);
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
    }
  }

  private static string ExtensionFor(ImageFormat format) => format switch
  {
    ImageFormat.Png => ".png",
    ImageFormat.Jpeg => ".jpg",
    ImageFormat.WebP => ".webp",
    ImageFormat.Avif => ".avif",
    ImageFormat.Gif => ".gif",
    ImageFormat.Svg => ".svg",
    ImageFormat.JpegXl => ".jxl",
    ImageFormat.Ico => ".ico",
    _ => ".bin",
  };
}
