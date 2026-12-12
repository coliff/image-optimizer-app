namespace ImageOptimizer.Core.Tests;

/// <summary>Exercises the replace-only-if-smaller-and-identical rules with fake optimizers.</summary>
public class EngineTests : IDisposable
{
  private readonly TestFiles _files = new();

  public void Dispose() => _files.Dispose();

  private sealed class FakeOptimizer(Func<OptimizationContext, CandidateSet> produce) : IFormatOptimizer
  {
    public ImageFormat Format => ImageFormat.Png;

    public Task<CandidateSet> CreateCandidatesAsync(OptimizationContext context, CancellationToken cancellationToken) =>
        Task.FromResult(produce(context));
  }

  private sealed class FakeVerifier(VerificationResult result) : IPixelVerifier
  {
    public int Calls { get; private set; }

    public Task<VerificationResult> VerifyAsync(ImageFormat format, string originalPath, string candidatePath, string workDirectory, CancellationToken cancellationToken)
    {
      Calls++;
      return Task.FromResult(result);
    }
  }

  private ImageOptimizerEngine Engine(Func<OptimizationContext, CandidateSet> produce, IPixelVerifier? verifier = null) =>
      new([new FakeOptimizer(produce)], verifier ?? new FakeVerifier(VerificationResult.Identical), Path.Combine(_files.Directory, "work"));

  private static Candidate WriteCandidate(OptimizationContext context, string name, int size)
  {
    var bytes = File.ReadAllBytes(context.InputPath)[..8].Concat(new byte[size - 8]).ToArray();
    var path = context.WorkFile(name);
    File.WriteAllBytes(path, bytes);
    return new Candidate(path);
  }

  [Fact]
  public async Task Replaces_original_with_smallest_candidate()
  {
    var path = _files.CopyFixture("unoptimized.png");
    var engine = Engine(ctx => new([WriteCandidate(ctx, "a.png", 900), WriteCandidate(ctx, "b.png", 500)]));

    var result = await engine.OptimizeAsync(path, new OptimizerSettings(), TestContext.Current.CancellationToken);

    Assert.Equal(OptimizationStatus.Optimized, result.Status);
    Assert.Equal(500, result.FinalSize);
    Assert.Equal(500, new FileInfo(path).Length);
    Assert.Equal([path], Directory.GetFiles(_files.Directory));
  }

  private static IOException Locked() => new("The file is in use.", unchecked((int)0x80070020));

  [Fact]
  public async Task Tries_again_while_another_program_has_the_file_open()
  {
    var attempts = 0;
    var result = await ImageOptimizerEngine.RetryWhileLockedAsync(
        () => ++attempts < 3 ? throw Locked() : "done", TestContext.Current.CancellationToken);

    Assert.Equal("done", result);
    Assert.Equal(3, attempts);
  }

  [Fact]
  public async Task Gives_up_when_the_file_stays_open()
  {
    var attempts = 0;
    await Assert.ThrowsAsync<IOException>(() => ImageOptimizerEngine.RetryWhileLockedAsync<int>(
        () => { attempts++; throw Locked(); }, TestContext.Current.CancellationToken));

    Assert.Equal(1 + ImageOptimizerEngine.LockedRetryDelays.Length, attempts);
  }

  [Fact]
  public async Task Other_errors_are_not_tried_again()
  {
    var attempts = 0;
    await Assert.ThrowsAsync<FileNotFoundException>(() => ImageOptimizerEngine.RetryWhileLockedAsync<int>(
        () => { attempts++; throw new FileNotFoundException(); }, TestContext.Current.CancellationToken));

    Assert.Equal(1, attempts);
  }

  [Fact]
  public void Only_sharing_and_lock_violations_count_as_locked()
  {
    Assert.True(ImageOptimizerEngine.IsLocked(Locked()));
    Assert.True(ImageOptimizerEngine.IsLocked(new IOException("", unchecked((int)0x80070021))));
    Assert.True(ImageOptimizerEngine.IsLocked(new IOException("", unchecked((int)0x80070497))));
    Assert.False(ImageOptimizerEngine.IsLocked(new IOException("", unchecked((int)0x80070070)))); // disk full
    Assert.False(ImageOptimizerEngine.IsLocked(new IOException("", 32)));
  }

  [Fact]
  public void Staging_copies_keep_the_image_extension_and_are_not_collected()
  {
    var original = new FileInfo(_files.CopyFixture("unoptimized.png"));

    var staging = ImageOptimizerEngine.StagingPath(original);

    Assert.Equal(original.DirectoryName, Path.GetDirectoryName(staging));
    Assert.Equal(".png", Path.GetExtension(staging));
    Assert.StartsWith("unoptimized.imageoptimizer-", Path.GetFileName(staging));
    Assert.True(ImageOptimizerEngine.IsStagingFile(staging));
    Assert.False(ImageOptimizerEngine.IsStagingFile(original.FullName));

    File.Copy(original.FullName, staging);
    Assert.Equal([original.FullName], FileCollector.Collect([_files.Directory, staging]));
  }

  [Fact]
  public async Task Leaves_original_untouched_when_candidate_is_not_smaller()
  {
    var path = _files.CopyFixture("unoptimized.png");
    var before = File.ReadAllBytes(path);
    var engine = Engine(ctx => new([WriteCandidate(ctx, "a.png", before.Length), WriteCandidate(ctx, "b.png", before.Length + 50)]));

    var result = await engine.OptimizeAsync(path, new OptimizerSettings(), TestContext.Current.CancellationToken);

    Assert.Equal(OptimizationStatus.AlreadyOptimized, result.Status);
    Assert.Equal(before, File.ReadAllBytes(path));
  }

  [Fact]
  public async Task Discards_candidates_whose_pixels_differ()
  {
    var path = _files.CopyFixture("unoptimized.png");
    var before = File.ReadAllBytes(path);
    var engine = Engine(ctx => new([WriteCandidate(ctx, "a.png", 100)]), new FakeVerifier(VerificationResult.Different));

    var result = await engine.OptimizeAsync(path, new OptimizerSettings(), TestContext.Current.CancellationToken);

    Assert.Equal(OptimizationStatus.Failed, result.Status);
    Assert.Equal(before, File.ReadAllBytes(path));
  }

  [Fact]
  public async Task Never_replaces_an_image_whose_pixels_could_not_be_checked()
  {
    var path = _files.CopyFixture("unoptimized.png");
    var before = File.ReadAllBytes(path);
    var engine = Engine(ctx => new([WriteCandidate(ctx, "a.png", 100)]), new FakeVerifier(VerificationResult.NotSupported));

    var result = await engine.OptimizeAsync(path, new OptimizerSettings(), TestContext.Current.CancellationToken);

    Assert.Equal(OptimizationStatus.Skipped, result.Status);
    Assert.Equal(Strings.CouldNotVerify, result.Message);
    Assert.Equal(before, File.ReadAllBytes(path));
    Assert.Equal([path], Directory.GetFiles(_files.Directory));
  }

  [Theory]
  [InlineData(ImageFormat.Svg, true)]
  [InlineData(ImageFormat.Png, false)]
  [InlineData(ImageFormat.Jpeg, false)]
  [InlineData(ImageFormat.WebP, false)]
  [InlineData(ImageFormat.Avif, false)]
  [InlineData(ImageFormat.JpegXl, false)]
  [InlineData(ImageFormat.Gif, false)]
  [InlineData(ImageFormat.Ico, false)]
  public void Only_svg_may_replace_the_original_without_a_pixel_check(ImageFormat format, bool allowed) =>
      Assert.Equal(allowed, ImageOptimizerEngine.MayReplaceUnchecked(format));

  [Fact]
  public async Task A_tool_that_takes_too_long_leaves_the_original_untouched()
  {
    var path = _files.CopyFixture("unoptimized.png");
    var before = File.ReadAllBytes(path);
    var engine = Engine(_ => throw new ToolTimedOutException("oxipng", TimeSpan.FromMinutes(15)));

    var result = await engine.OptimizeAsync(path, new OptimizerSettings(), TestContext.Current.CancellationToken);

    Assert.Equal(OptimizationStatus.Failed, result.Status);
    Assert.Equal(Strings.ToolTimedOut, result.Message);
    Assert.Equal("oxipng was stopped after 900 seconds", result.Detail);
    Assert.Equal(before, File.ReadAllBytes(path));
  }

  [Fact]
  public async Task Skips_verification_for_container_only_changes()
  {
    var path = _files.CopyFixture("unoptimized.png");
    var verifier = new FakeVerifier(VerificationResult.Different);
    var engine = Engine(ctx => new([WriteCandidate(ctx, "a.png", 100) with { PixelDataUntouched = true }]), verifier);

    var result = await engine.OptimizeAsync(path, new OptimizerSettings(), TestContext.Current.CancellationToken);

    Assert.Equal(OptimizationStatus.Optimized, result.Status);
    Assert.Equal(0, verifier.Calls);
  }

  [Fact]
  public async Task Tool_failures_leave_original_untouched()
  {
    var path = _files.CopyFixture("unoptimized.png");
    var before = File.ReadAllBytes(path);
    var engine = Engine(_ => throw new ToolFailedException("oxipng", 1, "boom"));

    var result = await engine.OptimizeAsync(path, new OptimizerSettings(), TestContext.Current.CancellationToken);

    Assert.Equal(OptimizationStatus.Failed, result.Status);
    // A plain, translated explanation for people, with the tool's own output kept as the detail.
    Assert.Equal(Strings.ToolFailed, result.Message);
    Assert.Equal("oxipng (exit code 1): boom", result.Detail);
    Assert.Equal(before, File.ReadAllBytes(path));
    Assert.Empty(Directory.GetDirectories(Path.Combine(_files.Directory, "work")));
  }

  [Fact]
  public async Task Does_not_overwrite_a_file_that_changed_meanwhile()
  {
    var path = _files.CopyFixture("unoptimized.png");
    var engine = Engine(ctx =>
    {
      File.AppendAllText(path, "edited by someone else");
      return new([WriteCandidate(ctx, "a.png", 100)]);
    });

    var result = await engine.OptimizeAsync(path, new OptimizerSettings(), TestContext.Current.CancellationToken);

    Assert.Equal(OptimizationStatus.Failed, result.Status);
    Assert.EndsWith("edited by someone else", File.ReadAllText(path));
  }

  [Fact]
  public async Task Respects_disabled_formats_and_unknown_files()
  {
    var path = _files.CopyFixture("unoptimized.png");
    var engine = Engine(ctx => new([WriteCandidate(ctx, "a.png", 100)]));

    var disabled = await engine.OptimizeAsync(path, new OptimizerSettings { OptimizePng = false }, TestContext.Current.CancellationToken);
    Assert.Equal(OptimizationStatus.Skipped, disabled.Status);

    var fake = _files.Write("fake.png", "hello"u8.ToArray());
    Assert.Equal(OptimizationStatus.Skipped, (await engine.OptimizeAsync(fake, new OptimizerSettings(), TestContext.Current.CancellationToken)).Status);

    var missing = await engine.OptimizeAsync(Path.Combine(_files.Directory, "gone.png"), new OptimizerSettings(), TestContext.Current.CancellationToken);
    Assert.Equal(OptimizationStatus.Failed, missing.Status);
  }

  [Fact]
  public async Task Preserves_modified_date_by_default()
  {
    var path = _files.CopyFixture("unoptimized.png");
    var date = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
    File.SetLastWriteTimeUtc(path, date);
    var engine = Engine(ctx => new([WriteCandidate(ctx, "a.png", 100)]));

    await engine.OptimizeAsync(path, new OptimizerSettings(), TestContext.Current.CancellationToken);

    Assert.Equal(date, File.GetLastWriteTimeUtc(path));
  }

  [Fact]
  public async Task Updates_modified_date_when_not_preserved()
  {
    var path = _files.CopyFixture("unoptimized.png");
    var date = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
    File.SetLastWriteTimeUtc(path, date);
    var engine = Engine(ctx => new([WriteCandidate(ctx, "a.png", 100)]));

    await engine.OptimizeAsync(path, new OptimizerSettings { PreserveModifiedDate = false }, TestContext.Current.CancellationToken);

    Assert.NotEqual(date, File.GetLastWriteTimeUtc(path));
  }

  [Fact]
  public void A_modified_date_that_cannot_be_restored_is_not_an_error()
  {
    var missing = Path.Combine(_files.Directory, "gone.png");

    Assert.False(ImageOptimizerEngine.TryRestoreModifiedDate(missing, new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc)));
  }

  [Fact]
  public void Leftovers_from_a_crash_are_cleaned_up_but_recent_ones_are_kept()
  {
    var workRoot = Path.Combine(_files.Directory, "work");
    var engine = Engine(ctx => new([]));
    var old = DateTime.UtcNow.AddDays(-2);

    var oldFolder = Directory.CreateDirectory(Path.Combine(workRoot, "old")).FullName;
    File.WriteAllText(Path.Combine(oldFolder, "input.png"), "x");
    Directory.SetLastWriteTimeUtc(oldFolder, old);
    var newFolder = Directory.CreateDirectory(Path.Combine(workRoot, "new")).FullName;

    var original = new FileInfo(_files.CopyFixture("unoptimized.png"));
    var staging = ImageOptimizerEngine.StagingPath(original);
    File.WriteAllText(staging, "half-written");
    var pending = Directory.CreateDirectory(Path.Combine(workRoot, "pending")).FullName;
    var record = Path.Combine(pending, "a.txt");
    File.WriteAllText(record, staging);
    File.SetLastWriteTimeUtc(record, old);

    // A note that points at something other than a staging copy must never delete it.
    var bogus = Path.Combine(pending, "b.txt");
    File.WriteAllText(bogus, original.FullName);
    File.SetLastWriteTimeUtc(bogus, old);

    engine.CleanUpLeftovers(TimeSpan.FromDays(1));

    Assert.False(Directory.Exists(oldFolder));
    Assert.True(Directory.Exists(newFolder));
    Assert.False(File.Exists(staging));
    Assert.False(File.Exists(record));
    Assert.True(File.Exists(original.FullName));
    Assert.False(File.Exists(bogus));
  }

  [Fact]
  public async Task A_read_only_image_leaves_no_work_folder_behind()
  {
    var path = _files.CopyFixture("unoptimized.png");
    File.SetAttributes(path, FileAttributes.ReadOnly);
    var engine = Engine(ctx => new([]));

    try
    {
      var result = await engine.OptimizeAsync(path, new OptimizerSettings(), TestContext.Current.CancellationToken);

      Assert.Equal(OptimizationStatus.AlreadyOptimized, result.Status);
      Assert.Empty(Directory.GetDirectories(Path.Combine(_files.Directory, "work")));
    }
    finally
    {
      File.SetAttributes(path, FileAttributes.Normal);
    }
  }

  [Fact]
  public void Old_work_folders_holding_read_only_files_are_cleaned_up()
  {
    var workRoot = Path.Combine(_files.Directory, "work");
    var engine = Engine(ctx => new([]));
    var folder = Directory.CreateDirectory(Path.Combine(workRoot, "old")).FullName;
    var input = Path.Combine(folder, "input.png");
    File.WriteAllText(input, "x");
    File.SetAttributes(input, FileAttributes.ReadOnly);
    Directory.SetLastWriteTimeUtc(folder, DateTime.UtcNow.AddDays(-2));

    try
    {
      engine.CleanUpLeftovers(TimeSpan.FromDays(1));

      Assert.False(Directory.Exists(folder));
    }
    finally
    {
      if (File.Exists(input))
        File.SetAttributes(input, FileAttributes.Normal);
    }
  }

  [Fact]
  public void A_complete_staging_copy_is_put_back_when_a_cut_short_swap_left_no_original()
  {
    var workRoot = Path.Combine(_files.Directory, "work");
    var engine = Engine(ctx => new([]));
    var old = DateTime.UtcNow.AddDays(-2);
    var pending = Directory.CreateDirectory(Path.Combine(workRoot, "pending")).FullName;

    // The swap was cut short after the original was removed: the staging copy is the only copy left.
    var lost = new FileInfo(Path.Combine(_files.Directory, "lost.png"));
    var complete = ImageOptimizerEngine.StagingPath(lost);
    File.WriteAllText(complete, "optimized");
    var completeRecord = Path.Combine(pending, "a.txt");
    File.WriteAllText(completeRecord, complete + "\nready");
    File.SetLastWriteTimeUtc(completeRecord, old);

    // A copy that was still being written is never put back, even when the original is missing.
    var gone = new FileInfo(Path.Combine(_files.Directory, "gone.png"));
    var partial = ImageOptimizerEngine.StagingPath(gone);
    File.WriteAllText(partial, "half-written");
    var partialRecord = Path.Combine(pending, "b.txt");
    File.WriteAllText(partialRecord, partial);
    File.SetLastWriteTimeUtc(partialRecord, old);

    // A complete copy whose original is still there is only a leftover.
    var kept = new FileInfo(_files.CopyFixture("unoptimized.png"));
    var keptBytes = File.ReadAllBytes(kept.FullName);
    var leftover = ImageOptimizerEngine.StagingPath(kept);
    File.WriteAllText(leftover, "optimized");
    var leftoverRecord = Path.Combine(pending, "c.txt");
    File.WriteAllText(leftoverRecord, leftover + "\nready");
    File.SetLastWriteTimeUtc(leftoverRecord, old);

    engine.CleanUpLeftovers(TimeSpan.FromDays(1));

    Assert.Equal("optimized", File.ReadAllText(lost.FullName));
    Assert.False(File.Exists(complete));
    Assert.False(File.Exists(partial));
    Assert.False(File.Exists(gone.FullName));
    Assert.Equal(keptBytes, File.ReadAllBytes(kept.FullName));
    Assert.False(File.Exists(leftover));
    Assert.Empty(Directory.GetFiles(pending));
  }

  [Fact]
  public void Discarding_a_staging_copy_restores_a_missing_original_but_never_overwrites_one()
  {
    var missing = new FileInfo(Path.Combine(_files.Directory, "missing.png"));
    var restored = ImageOptimizerEngine.StagingPath(missing);
    File.WriteAllText(restored, "optimized");
    Assert.True(ImageOptimizerEngine.TryDiscardStaging(restored, missing.FullName, mayRestore: true));
    Assert.Equal("optimized", File.ReadAllText(missing.FullName));
    Assert.False(File.Exists(restored));

    var present = new FileInfo(_files.CopyFixture("unoptimized.png"));
    var bytes = File.ReadAllBytes(present.FullName);
    var deleted = ImageOptimizerEngine.StagingPath(present);
    File.WriteAllText(deleted, "optimized");
    Assert.True(ImageOptimizerEngine.TryDiscardStaging(deleted, present.FullName, mayRestore: true));
    Assert.Equal(bytes, File.ReadAllBytes(present.FullName));
    Assert.False(File.Exists(deleted));

    // Before the swap started, a missing original was removed by someone else, so it isn't brought back.
    var removed = new FileInfo(Path.Combine(_files.Directory, "removed.png"));
    var notStarted = ImageOptimizerEngine.StagingPath(removed);
    File.WriteAllText(notStarted, "optimized");
    Assert.True(ImageOptimizerEngine.TryDiscardStaging(notStarted, removed.FullName, mayRestore: false));
    Assert.False(File.Exists(removed.FullName));
    Assert.False(File.Exists(notStarted));
  }

  [Fact]
  public void A_staging_copy_names_its_original()
  {
    var original = new FileInfo(Path.Combine(_files.Directory, "my.photo.JPG"));

    Assert.Equal(original.FullName, ImageOptimizerEngine.OriginalPathFor(ImageOptimizerEngine.StagingPath(original)));
    Assert.Null(ImageOptimizerEngine.OriginalPathFor(original.FullName));
    Assert.Null(ImageOptimizerEngine.OriginalPathFor(Path.Combine(_files.Directory, ".imageoptimizer-1a2b3c4d.png")));
  }

  [Theory]
  [InlineData(1176, true)]   // ERROR_UNABLE_TO_MOVE_REPLACEMENT
  [InlineData(1177, true)]   // ERROR_UNABLE_TO_MOVE_REPLACEMENT_2
  [InlineData(1175, false)]  // ERROR_UNABLE_TO_REMOVE_REPLACED: the original is untouched
  [InlineData(32, false)]    // ERROR_SHARING_VIOLATION
  public void Only_a_swap_that_already_removed_the_original_counts_as_cut_short(int error, bool cutShort) =>
      Assert.Equal(cutShort, ImageOptimizerEngine.IsSwapCutShort(new IOException("x", unchecked((int)0x80070000) | error)));

  [Fact]
  public async Task Optimizing_leaves_no_staging_notes_behind()
  {
    var path = _files.CopyFixture("unoptimized.png");
    var engine = Engine(ctx => new([WriteCandidate(ctx, "a.png", 100)]));

    await engine.OptimizeAsync(path, new OptimizerSettings(), TestContext.Current.CancellationToken);

    var pending = Path.Combine(_files.Directory, "work", "pending");
    Assert.Empty(Directory.Exists(pending) ? Directory.GetFiles(pending) : []);
  }

  [Theory]
  [InlineData(ImageFormat.Avif, true, true)]
  [InlineData(ImageFormat.JpegXl, true, true)]
  [InlineData(ImageFormat.Png, true, false)]
  [InlineData(ImageFormat.Avif, false, false)]
  public void Only_maximum_compression_avif_and_jpeg_xl_take_turns(ImageFormat format, bool maximum, bool heavy) =>
      Assert.Equal(heavy, ImageOptimizerEngine.IsHeavy(format, new OptimizerSettings { MaximumCompression = maximum }));
}
