namespace ImageOptimizer.Core.Tests;

/// <summary>
/// Runs the real optimizers. They are skipped when a tool isn't installed, unless
/// IMAGEOPTIMIZER_REQUIRE_TOOLS=1 is set (as it is in CI, where the bundled tools are downloaded).
/// </summary>
public class ToolIntegrationTests : IDisposable
{
  private readonly TestFiles _files = new();
  private readonly ToolRunner _tools = new();

  public void Dispose() => _files.Dispose();

  private void RequireTools(params string[] tools) => ToolRequirements.Require(_tools, tools);

  private ImageOptimizerEngine Engine() =>
      ImageOptimizerEngine.CreateDefault(_tools, new TrustingBitmapVerifier());

  [Fact]
  public async Task Png_gets_smaller()
  {
    RequireTools("oxipng");
    var path = _files.CopyFixture("unoptimized.png");
    var before = new FileInfo(path).Length;

    var result = await Engine().OptimizeAsync(path, new OptimizerSettings(), TestContext.Current.CancellationToken);

    Assert.Equal(OptimizationStatus.Optimized, result.Status);
    Assert.True(new FileInfo(path).Length < before);
    Assert.Equal(ImageFormat.Png, ImageFormats.Detect(path));
  }

  [Fact]
  public async Task Png_with_maximum_compression_gets_smaller()
  {
    RequireTools("oxipng");
    var path = _files.CopyFixture("unoptimized.png");

    var result = await Engine().OptimizeAsync(path, new OptimizerSettings { MaximumCompression = true }, TestContext.Current.CancellationToken);

    Assert.Equal(OptimizationStatus.Optimized, result.Status);
  }

  [Fact]
  public async Task Already_optimized_png_is_left_alone()
  {
    RequireTools("oxipng");
    var path = _files.CopyFixture("optimized.png");
    var before = File.ReadAllBytes(path);

    var result = await Engine().OptimizeAsync(path, new OptimizerSettings(), TestContext.Current.CancellationToken);

    Assert.Equal(OptimizationStatus.AlreadyOptimized, result.Status);
    Assert.Equal(before, File.ReadAllBytes(path));
  }

  [Theory]
  [InlineData(6, true)]
  [InlineData(1, false)]
  public async Task Png_keeps_exif_only_when_it_rotates_the_image(ushort orientation, bool kept)
  {
    RequireTools("oxipng");
    var png = TestFiles.WithPngExifOrientation(File.ReadAllBytes(TestFiles.FixturePath("unoptimized.png")), orientation);
    var path = _files.Write("rotated.png", png);

    var result = await Engine().OptimizeAsync(path, new OptimizerSettings(), TestContext.Current.CancellationToken);

    Assert.Equal(OptimizationStatus.Optimized, result.Status);
    Assert.Equal(kept ? orientation : null, ImageInspector.GetPngExifOrientation(File.ReadAllBytes(path)));
  }

  [Fact]
  public async Task Png_keeps_only_the_orientation_of_a_rotated_photo()
  {
    RequireTools("oxipng");
    var png = TestFiles.WithPngExif(File.ReadAllBytes(TestFiles.FixturePath("unoptimized.png")), TestFiles.CameraExifTiff(6));
    var path = _files.Write("phone.png", png);

    var result = await Engine().OptimizeAsync(path, new OptimizerSettings(), TestContext.Current.CancellationToken);

    Assert.Equal(OptimizationStatus.Optimized, result.Status);
    var optimized = File.ReadAllBytes(path);
    Assert.Equal(6, ImageInspector.GetPngExifOrientation(optimized));
    Assert.False(TestFiles.HasCameraExif(optimized));
  }

  [Fact]
  public async Task Png_keeps_all_exif_when_metadata_is_kept()
  {
    RequireTools("oxipng");
    var png = TestFiles.WithPngExif(File.ReadAllBytes(TestFiles.FixturePath("unoptimized.png")), TestFiles.CameraExifTiff(6));
    var path = _files.Write("phone.png", png);

    var result = await Engine().OptimizeAsync(path, new OptimizerSettings { StripMetadata = false }, TestContext.Current.CancellationToken);

    Assert.Equal(OptimizationStatus.Optimized, result.Status);
    Assert.True(TestFiles.HasCameraExif(File.ReadAllBytes(path)));
  }

  [Fact]
  public async Task Animated_png_is_left_alone()
  {
    var path = _files.Write("anim.png", TestFiles.MakeAnimatedPng(File.ReadAllBytes(TestFiles.FixturePath("unoptimized.png"))));
    var before = File.ReadAllBytes(path);

    var result = await Engine().OptimizeAsync(path, new OptimizerSettings(), TestContext.Current.CancellationToken);

    Assert.Equal(OptimizationStatus.Skipped, result.Status);
    Assert.Equal(before, File.ReadAllBytes(path));
  }

  [Fact]
  public async Task Jpeg_gets_smaller()
  {
    RequireTools("jpegtran");
    var path = _files.CopyFixture("photo.jpg");
    var before = new FileInfo(path).Length;

    var result = await Engine().OptimizeAsync(path, new OptimizerSettings(), TestContext.Current.CancellationToken);

    Assert.Equal(OptimizationStatus.Optimized, result.Status);
    Assert.True(new FileInfo(path).Length < before);
    Assert.Equal(ImageFormat.Jpeg, ImageFormats.Detect(path));
  }

  [Fact]
  public async Task Jpeg_keeps_exif_orientation()
  {
    RequireTools("jpegtran");
    var jpeg = TestFiles.WithExifOrientation(File.ReadAllBytes(TestFiles.FixturePath("photo.jpg")), 6);
    var path = _files.Write("rotated.jpg", jpeg);

    var result = await Engine().OptimizeAsync(path, new OptimizerSettings(), TestContext.Current.CancellationToken);

    Assert.Equal(OptimizationStatus.Optimized, result.Status);
    Assert.Equal(6, ImageInspector.GetJpegExifOrientation(File.ReadAllBytes(path)));
  }

  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task Jpeg_keeps_only_the_orientation_of_a_rotated_photo(bool progressive)
  {
    RequireTools("jpegtran");
    var jpeg = TestFiles.WithJpegExif(File.ReadAllBytes(TestFiles.FixturePath("photo.jpg")), TestFiles.CameraExifTiff(6));
    var path = _files.Write("phone.jpg", jpeg);

    var settings = new OptimizerSettings { AllowProgressiveJpeg = progressive };
    var result = await Engine().OptimizeAsync(path, settings, TestContext.Current.CancellationToken);

    Assert.Equal(OptimizationStatus.Optimized, result.Status);
    var optimized = File.ReadAllBytes(path);
    Assert.Equal(6, ImageInspector.GetJpegExifOrientation(optimized));
    Assert.False(TestFiles.HasCameraExif(optimized));
  }

  [Fact]
  public async Task Jpeg_keeps_all_exif_when_metadata_is_kept()
  {
    RequireTools("jpegtran");
    var jpeg = TestFiles.WithJpegExif(File.ReadAllBytes(TestFiles.FixturePath("photo.jpg")), TestFiles.CameraExifTiff(6));
    var path = _files.Write("phone.jpg", jpeg);

    var result = await Engine().OptimizeAsync(path, new OptimizerSettings { StripMetadata = false }, TestContext.Current.CancellationToken);

    Assert.Equal(OptimizationStatus.Optimized, result.Status);
    Assert.True(TestFiles.HasCameraExif(File.ReadAllBytes(path)));
  }

  [Fact]
  public async Task Lossless_webp_gets_smaller_with_identical_pixels()
  {
    RequireTools("cwebp", "dwebp", "webpmux");
    var path = _files.CopyFixture("lossless.webp");
    var before = new FileInfo(path).Length;

    var result = await Engine().OptimizeAsync(path, new OptimizerSettings(), TestContext.Current.CancellationToken);

    Assert.Equal(OptimizationStatus.Optimized, result.Status);
    Assert.True(new FileInfo(path).Length < before);
    Assert.True(ImageInspector.InspectWebP(File.ReadAllBytes(path)).IsStillLossless);

    var verifier = new WebPPixelVerifier(_tools);
    Assert.Equal(VerificationResult.Identical,
        await verifier.VerifyAsync(ImageFormat.WebP, TestFiles.FixturePath("lossless.webp"), path, _files.Directory, TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task Lossy_webp_is_never_reencoded()
  {
    RequireTools("cwebp", "dwebp", "webpmux");
    var path = _files.CopyFixture("lossy.webp");
    var before = File.ReadAllBytes(path);

    var result = await Engine().OptimizeAsync(path, new OptimizerSettings(), TestContext.Current.CancellationToken);

    Assert.Equal(OptimizationStatus.Skipped, result.Status);
    Assert.Equal(before, File.ReadAllBytes(path));
  }

  [Theory]
  [InlineData("lossy.webp")]
  [InlineData("lossless.webp")]
  public async Task Webp_keeps_exif_that_turns_the_image(string fixture)
  {
    RequireTools("cwebp", "dwebp", "webpmux");
    var exif = _files.Write("rotate.exif", TestFiles.ExifTiff(6));
    var xmp = _files.Write("camera.xmp", "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\"/></x:xmpmeta>"u8.ToArray());
    var withExif = Path.Combine(_files.Directory, "with-exif.webp");
    var path = Path.Combine(_files.Directory, "photo.webp");
    await _tools.RunAsync("webpmux", ["-set", "exif", exif, TestFiles.FixturePath(fixture), "-o", withExif], TestContext.Current.CancellationToken);
    await _tools.RunAsync("webpmux", ["-set", "xmp", xmp, withExif, "-o", path], TestContext.Current.CancellationToken);

    var result = await Engine().OptimizeAsync(path, new OptimizerSettings(), TestContext.Current.CancellationToken);

    Assert.Equal(OptimizationStatus.Optimized, result.Status);
    var info = ImageInspector.InspectWebP(File.ReadAllBytes(path));
    Assert.Equal(6, info.ExifOrientation);
    Assert.False(info.HasXmp);
  }

  [Theory]
  [InlineData("lossy.webp")]
  [InlineData("lossless.webp")]
  public async Task Webp_keeps_only_the_orientation_of_a_rotated_photo(string fixture)
  {
    RequireTools("cwebp", "dwebp", "webpmux");
    var exif = _files.Write("camera.exif", TestFiles.CameraExifTiff(6));
    var path = Path.Combine(_files.Directory, "phone.webp");
    await _tools.RunAsync("webpmux", ["-set", "exif", exif, TestFiles.FixturePath(fixture), "-o", path], TestContext.Current.CancellationToken);

    var result = await Engine().OptimizeAsync(path, new OptimizerSettings(), TestContext.Current.CancellationToken);

    Assert.Equal(OptimizationStatus.Optimized, result.Status);
    var optimized = File.ReadAllBytes(path);
    Assert.Equal(6, ImageInspector.InspectWebP(optimized).ExifOrientation);
    Assert.False(TestFiles.HasCameraExif(optimized));
  }

  [Fact]
  public async Task Webp_verifier_spots_different_pixels()
  {
    RequireTools("dwebp");
    var verifier = new WebPPixelVerifier(_tools);
    var result = await verifier.VerifyAsync(ImageFormat.WebP, TestFiles.FixturePath("lossless.webp"), TestFiles.FixturePath("lossy.webp"), _files.Directory, TestContext.Current.CancellationToken);
    Assert.Equal(VerificationResult.Different, result);
  }

  [Fact]
  public async Task Lossless_avif_gets_smaller_with_identical_pixels()
  {
    RequireTools("avifenc", "avifdec");
    var path = _files.CopyFixture("lossless.avif");
    var before = new FileInfo(path).Length;

    var result = await Engine().OptimizeAsync(path, new OptimizerSettings(), TestContext.Current.CancellationToken);

    Assert.Equal(OptimizationStatus.Optimized, result.Status);
    Assert.True(new FileInfo(path).Length < before);
    var original = AvifInspector.Inspect(File.ReadAllBytes(TestFiles.FixturePath("lossless.avif")));
    var optimized = AvifInspector.Inspect(File.ReadAllBytes(path));
    Assert.True(optimized.SameAppearance(original));
    Assert.Equal(1, optimized.Rotation);
    Assert.Null(optimized.Exif);
    Assert.Null(optimized.Xmp);

    var verifier = new AvifPixelVerifier(_tools);
    Assert.Equal(VerificationResult.Identical,
        await verifier.VerifyAsync(ImageFormat.Avif, TestFiles.FixturePath("lossless.avif"), path, _files.Directory, TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task Avif_keeps_metadata_when_asked()
  {
    RequireTools("avifenc", "avifdec");
    var path = _files.CopyFixture("lossless.avif");

    var result = await Engine().OptimizeAsync(path, new OptimizerSettings { StripMetadata = false, MaximumCompression = true }, TestContext.Current.CancellationToken);

    Assert.Equal(OptimizationStatus.Optimized, result.Status);
    var original = AvifInspector.Inspect(File.ReadAllBytes(TestFiles.FixturePath("lossless.avif")));
    var optimized = AvifInspector.Inspect(File.ReadAllBytes(path));
    Assert.Equal(original.ExifTiff, optimized.ExifTiff);
    Assert.Equal(original.Xmp, optimized.Xmp);
  }

  [Fact]
  public async Task Lossy_avif_is_never_reencoded()
  {
    var path = _files.CopyFixture("lossy.avif");
    var before = File.ReadAllBytes(path);

    var result = await Engine().OptimizeAsync(path, new OptimizerSettings(), TestContext.Current.CancellationToken);

    Assert.Equal(OptimizationStatus.Skipped, result.Status);
    Assert.Contains("Lossy AVIF", result.Message);
    Assert.Equal(before, File.ReadAllBytes(path));
  }

  [Fact]
  public async Task Avif_verifier_spots_different_pixels()
  {
    RequireTools("avifenc", "avifdec");
    var path = _files.CopyFixture("lossless.avif");
    var bytes = File.ReadAllBytes(path);
    // Re-encode the same container settings with a lossy quality, so only the pixels differ.
    var planes = Path.Combine(_files.Directory, "planes.y4m");
    var lossy = Path.Combine(_files.Directory, "lossy444.avif");
    await _tools.RunAsync("avifdec", [path, planes], TestContext.Current.CancellationToken);
    await _tools.RunAsync("avifenc", ["-q", "60", "--cicp", "1/2/0", "--irot", "1", planes, lossy], TestContext.Current.CancellationToken);

    var verifier = new AvifPixelVerifier(_tools);
    var result = await verifier.VerifyAsync(ImageFormat.Avif, path, lossy, _files.Directory, TestContext.Current.CancellationToken);
    Assert.Equal(VerificationResult.Different, result);
    Assert.Equal(bytes, File.ReadAllBytes(path));
  }

  [Fact]
  public async Task Lossless_jpeg_xl_gets_smaller_with_identical_pixels()
  {
    RequireTools("cjxl", "djxl");
    var path = _files.CopyFixture("lossless.jxl");
    var before = new FileInfo(path).Length;

    var result = await Engine().OptimizeAsync(path, new OptimizerSettings(), TestContext.Current.CancellationToken);

    Assert.Equal(OptimizationStatus.Optimized, result.Status);
    Assert.True(new FileInfo(path).Length < before);
    var original = JxlInspector.Inspect(File.ReadAllBytes(TestFiles.FixturePath("lossless.jxl")));
    var optimized = JxlInspector.Inspect(File.ReadAllBytes(path));
    Assert.True(optimized.SameAppearance(original));
    Assert.Null(optimized.Exif);
    Assert.Null(optimized.Xmp);

    var verifier = new JxlPixelVerifier(_tools);
    Assert.Equal(VerificationResult.Identical,
        await verifier.VerifyAsync(ImageFormat.JpegXl, TestFiles.FixturePath("lossless.jxl"), path, _files.Directory, TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task Jpeg_xl_keeps_metadata_when_asked()
  {
    RequireTools("cjxl", "djxl");
    var path = _files.CopyFixture("lossless.jxl");

    var result = await Engine().OptimizeAsync(path, new OptimizerSettings { StripMetadata = false, MaximumCompression = true }, TestContext.Current.CancellationToken);

    Assert.Equal(OptimizationStatus.Optimized, result.Status);
    var original = JxlInspector.Inspect(File.ReadAllBytes(TestFiles.FixturePath("lossless.jxl")));
    var optimized = JxlInspector.Inspect(File.ReadAllBytes(path));
    Assert.Equal(original.ExifTiff, optimized.ExifTiff);
    Assert.Equal(original.Xmp, optimized.Xmp);
  }

  [Fact]
  public async Task Recompressed_jpeg_in_jpeg_xl_still_rebuilds_the_same_jpeg()
  {
    RequireTools("cjxl", "djxl");
    var path = _files.CopyFixture("recompressed-jpeg.jxl");
    var before = new FileInfo(path).Length;

    var result = await Engine().OptimizeAsync(path, new OptimizerSettings(), TestContext.Current.CancellationToken);

    Assert.Equal(OptimizationStatus.Optimized, result.Status);
    Assert.True(new FileInfo(path).Length < before);
    Assert.True(JxlInspector.Inspect(File.ReadAllBytes(path)).HasJpegReconstruction);
    var jpeg = Path.Combine(_files.Directory, "rebuilt.jpg");
    await _tools.RunAsync("djxl", [path, jpeg, "--reconstruct_jpeg"], TestContext.Current.CancellationToken);
    Assert.Equal(File.ReadAllBytes(TestFiles.FixturePath("photo.jpg")), File.ReadAllBytes(jpeg));
  }

  [Theory]
  [InlineData("lossy.jxl", "Lossy JPEG XL")]
  [InlineData("animated.jxl", "Animated JPEG XL")]
  public async Task Lossy_or_animated_jpeg_xl_is_never_reencoded(string fixture, string reason)
  {
    var path = _files.CopyFixture(fixture);
    var before = File.ReadAllBytes(path);

    var result = await Engine().OptimizeAsync(path, new OptimizerSettings(), TestContext.Current.CancellationToken);

    Assert.Equal(OptimizationStatus.Skipped, result.Status);
    Assert.Contains(reason, result.Message);
    Assert.Equal(before, File.ReadAllBytes(path));
  }

  [Fact]
  public async Task Jpeg_xl_verifier_spots_different_pixels()
  {
    RequireTools("cjxl", "djxl");
    var path = _files.CopyFixture("lossless.jxl");
    // Re-encode with the same header but slightly different pixels (lossy modular, no XYB).
    var lossy = Path.Combine(_files.Directory, "near-lossless.jxl");
    await _tools.RunAsync("cjxl", [path, lossy, "--distance", "0.5", "--modular", "1", "--disable_perceptual_optimizations", "--quiet"], TestContext.Current.CancellationToken);

    var verifier = new JxlPixelVerifier(_tools);
    var result = await verifier.VerifyAsync(ImageFormat.JpegXl, path, lossy, _files.Directory, TestContext.Current.CancellationToken);
    Assert.Equal(VerificationResult.Different, result);
  }

  [Fact]
  public async Task Gif_is_optimized_or_left_alone()
  {
    RequireTools("gifsicle");
    var path = _files.CopyFixture("animation.gif");
    var before = new FileInfo(path).Length;

    var result = await Engine().OptimizeAsync(path, new OptimizerSettings(), TestContext.Current.CancellationToken);

    Assert.Contains(result.Status, new[] { OptimizationStatus.Optimized, OptimizationStatus.AlreadyOptimized });
    Assert.True(new FileInfo(path).Length <= before);
    Assert.Equal(ImageFormat.Gif, ImageFormats.Detect(path));
  }

  [Fact]
  public async Task Svg_gets_smaller_with_svgo()
  {
    ToolRequirements.RequireFile(_tools, SvgOptimizer.ScriptName);
    var path = _files.CopyFixture("drawing.svg");
    var before = new FileInfo(path).Length;

    var result = await Engine().OptimizeAsync(path, new OptimizerSettings(), TestContext.Current.CancellationToken);

    Assert.Equal(OptimizationStatus.Optimized, result.Status);
    Assert.True(new FileInfo(path).Length < before);
    var svg = File.ReadAllText(path);
    Assert.StartsWith("<svg", svg);
    Assert.DoesNotContain("inkscape", svg);
    Assert.Contains("viewBox", svg);
  }

  [Fact]
  public async Task Svg_larger_than_the_limit_is_left_untouched()
  {
    var path = _files.CopyFixture("drawing.svg");
    var svgo = new SvgOptimizer(() => null) { MaxFileSize = 10 };
    var context = new OptimizationContext(path, _files.Directory, new OptimizerSettings());

    var set = await svgo.CreateCandidatesAsync(context, TestContext.Current.CancellationToken);

    Assert.Equal(Strings.SvgTooLarge, set.SkipReason);
  }

  [Fact]
  public async Task Svgo_is_stopped_at_its_time_limit_and_the_next_file_still_works()
  {
    ToolRequirements.RequireFile(_tools, SvgOptimizer.ScriptName);
    var rects = string.Concat(Enumerable.Range(0, 500).Select(i => $"<rect x=\"{i}\" y=\"0\" width=\"1.000\" height=\"1.000\" fill=\"#ff0000\"/>"));
    var path = _files.Write("large.svg", System.Text.Encoding.UTF8.GetBytes($"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 500 1\">{rects}</svg>"));
    var svgo = new SvgOptimizer(() => _tools.LocateFile(SvgOptimizer.ScriptName)) { TimeLimit = TimeSpan.FromMilliseconds(1) };
    var context = new OptimizationContext(path, _files.Directory, new OptimizerSettings());

    var ex = await Assert.ThrowsAsync<ToolTimedOutException>(() => svgo.CreateCandidatesAsync(context, TestContext.Current.CancellationToken));
    Assert.Equal("svgo", ex.Tool);

    svgo.TimeLimit = TimeSpan.FromMinutes(2);
    var set = await svgo.CreateCandidatesAsync(context, TestContext.Current.CancellationToken);
    Assert.Single(set.Candidates);
  }

  [Fact]
  public async Task Svg_keeps_ids_that_other_files_may_point_at()
  {
    ToolRequirements.RequireFile(_tools, SvgOptimizer.ScriptName);
    // Nothing in the file uses these ids, but a page could (icons.svg#home, CSS or a #fragment link).
    var path = _files.Write("icons.svg", """
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 10 10">
          <!-- comment -->
          <g id="home-icon"><rect id="background" width="10" height="10" fill="#ff0000"/></g>
        </svg>
        """u8.ToArray());

    var result = await Engine().OptimizeAsync(path, new OptimizerSettings(), TestContext.Current.CancellationToken);

    Assert.Equal(OptimizationStatus.Optimized, result.Status);
    var svg = File.ReadAllText(path);
    Assert.Contains("id=\"home-icon\"", svg);
    Assert.Contains("id=\"background\"", svg);
  }

  [Fact]
  public async Task Svg_sprite_keeps_its_symbols()
  {
    ToolRequirements.RequireFile(_tools, SvgOptimizer.ScriptName);
    // Nothing inside a sprite shows its symbols: pages do, with <use href="icons.svg#home">.
    var path = _files.Write("sprite.svg", """
        <svg xmlns="http://www.w3.org/2000/svg">
          <!-- icons -->
          <defs><linearGradient id="fade"><stop offset="0" stop-color="#ff0000"/></linearGradient></defs>
          <symbol id="home" viewBox="0 0 10 10"><path d="M0,0 L10,0 L10,10 Z"/></symbol>
          <symbol id="search" viewBox="0 0 10 10"><circle cx="5" cy="5" r="4"/></symbol>
          <g id="hidden-layer" display="none"><rect width="10" height="10"/></g>
        </svg>
        """u8.ToArray());

    var result = await Engine().OptimizeAsync(path, new OptimizerSettings(), TestContext.Current.CancellationToken);

    Assert.Equal(OptimizationStatus.Optimized, result.Status);
    var svg = File.ReadAllText(path);
    Assert.DoesNotContain("icons", svg);
    foreach (var id in new[] { "fade", "home", "search", "hidden-layer" })
      Assert.Contains($"id=\"{id}\"", svg);
  }

  [Fact]
  public async Task Inkscape_svg_is_still_optimized_when_its_editor_data_is_removed()
  {
    ToolRequirements.RequireFile(_tools, SvgOptimizer.ScriptName);
    var path = _files.Write("inkscape.svg", """
        <svg xmlns="http://www.w3.org/2000/svg" xmlns:sodipodi="http://sodipodi.sourceforge.net/DTD/sodipodi-0.dtd" viewBox="0 0 10 10">
          <!-- <g id="old-layer"/> -->
          <metadata id="metadata1"/>
          <sodipodi:namedview id="base" pagecolor="#ffffff"/>
          <g id="layer1"><rect width="10" height="10" fill="#ff0000"/></g>
        </svg>
        """u8.ToArray());

    var result = await Engine().OptimizeAsync(path, new OptimizerSettings(), TestContext.Current.CancellationToken);

    Assert.Equal(OptimizationStatus.Optimized, result.Status);
    var svg = File.ReadAllText(path);
    Assert.DoesNotContain("namedview", svg);
    Assert.Contains("id=\"layer1\"", svg);
  }

  [Fact]
  public async Task Svg_without_ids_still_loses_its_hidden_parts()
  {
    ToolRequirements.RequireFile(_tools, SvgOptimizer.ScriptName);
    var path = _files.Write("hidden.svg", """
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 10 10">
          <g display="none"><rect width="10" height="10" fill="#00ff00"/></g>
          <rect width="10" height="10" fill="#ff0000"/>
        </svg>
        """u8.ToArray());

    var result = await Engine().OptimizeAsync(path, new OptimizerSettings(), TestContext.Current.CancellationToken);

    Assert.Equal(OptimizationStatus.Optimized, result.Status);
    Assert.DoesNotContain("display", File.ReadAllText(path));
  }

  [Theory]
  [InlineData("@media (prefers-color-scheme: dark) { .a { fill: #fff } }")]
  [InlineData(".a:hover { fill: #fff }")]
  public async Task Svg_keeps_style_rules_that_only_apply_some_of_the_time(string rule)
  {
    ToolRequirements.RequireFile(_tools, SvgOptimizer.ScriptName);
    // Like a favicon that turns white in dark mode. Moving ".a" onto the rect as a style attribute would beat the rule.
    var path = _files.Write("favicon.svg", System.Text.Encoding.UTF8.GetBytes($$"""
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 10 10">
          <!-- favicon -->
          <style>.a { fill: #000000 } {{rule}}</style>
          <rect class="a" width="10" height="10"/>
        </svg>
        """));

    var result = await Engine().OptimizeAsync(path, new OptimizerSettings(), TestContext.Current.CancellationToken);

    Assert.Equal(OptimizationStatus.Optimized, result.Status);
    var svg = File.ReadAllText(path);
    Assert.Contains("class=\"a\"", svg);
    Assert.DoesNotContain("style=", svg);
    Assert.Contains("#fff", svg);
  }

  [Fact]
  public async Task Svg_keeps_metadata_when_asked()
  {
    ToolRequirements.RequireFile(_tools, SvgOptimizer.ScriptName);
    var path = _files.CopyFixture("drawing.svg");

    var result = await Engine().OptimizeAsync(path, new OptimizerSettings { StripMetadata = false, MaximumCompression = true }, TestContext.Current.CancellationToken);

    Assert.Equal(OptimizationStatus.Optimized, result.Status);
    Assert.Contains("<metadata>", File.ReadAllText(path));
  }

  [Fact]
  public async Task Jpeg_with_data_after_the_image_is_left_alone()
  {
    // Like a motion photo, whose video follows the JPEG.
    byte[] jpeg = [.. File.ReadAllBytes(TestFiles.FixturePath("photo.jpg")), .. "\0\0\0\u0018ftyp"u8, .. "mp42"u8, .. new byte[5000]];
    var path = _files.Write("motion.jpg", jpeg);

    var result = await Engine().OptimizeAsync(path, new OptimizerSettings(), TestContext.Current.CancellationToken);

    Assert.Equal(OptimizationStatus.Skipped, result.Status);
    Assert.Equal(jpeg, File.ReadAllBytes(path));
  }

  [Fact]
  public async Task Svg_that_is_not_utf8_is_left_alone()
  {
    // "café" in Latin-1, which would come out as a replacement character if read as UTF-8.
    byte[] svg = [.. "<?xml version=\"1.0\" encoding=\"ISO-8859-1\"?><svg xmlns=\"http://www.w3.org/2000/svg\"><text>caf"u8, 0xE9, .. "</text></svg>"u8];
    var path = _files.Write("latin1.svg", svg);

    var result = await Engine().OptimizeAsync(path, new OptimizerSettings(), TestContext.Current.CancellationToken);

    Assert.Equal(OptimizationStatus.Skipped, result.Status);
    Assert.Equal(svg, File.ReadAllBytes(path));
  }

  [Fact]
  public async Task Deeply_nested_svg_is_left_alone_without_crashing()
  {
    ToolRequirements.RequireFile(_tools, SvgOptimizer.ScriptName);
    const int depth = 50_000;
    var svg = System.Text.Encoding.UTF8.GetBytes(
        "<svg xmlns=\"http://www.w3.org/2000/svg\">" + string.Concat(Enumerable.Repeat("<g >", depth)) +
        "<rect width=\"1\" height=\"1\"/>" + string.Concat(Enumerable.Repeat("</g>", depth)) + "</svg>");
    var path = _files.Write("deep.svg", svg);
    var engine = Engine();

    var result = await engine.OptimizeAsync(path, new OptimizerSettings(), TestContext.Current.CancellationToken);

    Assert.Equal(OptimizationStatus.Skipped, result.Status);
    Assert.Equal(svg, File.ReadAllBytes(path));

    // The shared SVGO engine still works afterwards.
    var next = _files.CopyFixture("drawing.svg");
    Assert.Equal(OptimizationStatus.Optimized, (await engine.OptimizeAsync(next, new OptimizerSettings(), TestContext.Current.CancellationToken)).Status);
  }

  [Fact]
  public async Task Invalid_svg_is_left_alone()
  {
    ToolRequirements.RequireFile(_tools, SvgOptimizer.ScriptName);
    var path = _files.Write("broken.svg", "<svg xmlns=\"http://www.w3.org/2000/svg\"><g></svg>"u8.ToArray());
    var before = File.ReadAllBytes(path);

    var result = await Engine().OptimizeAsync(path, new OptimizerSettings(), TestContext.Current.CancellationToken);

    Assert.Equal(OptimizationStatus.Failed, result.Status);
    Assert.Equal(before, File.ReadAllBytes(path));
  }

  [Fact]
  public async Task Cut_off_jpeg_is_left_alone()
  {
    RequireTools("jpegtran");
    var photo = File.ReadAllBytes(TestFiles.FixturePath("photo.jpg"));
    var jpeg = photo[..(photo.Length * 2 / 3)];
    var path = _files.Write("cut-off.jpg", jpeg);

    var result = await Engine().OptimizeAsync(path, new OptimizerSettings(), TestContext.Current.CancellationToken);

    Assert.Equal(OptimizationStatus.Skipped, result.Status);
    Assert.Equal(jpeg, File.ReadAllBytes(path));
  }

  [Fact]
  public async Task Tools_work_when_the_temporary_folder_has_letters_outside_the_windows_code_page()
  {
    RequireTools("jpegtran", "gifsicle", "avifenc", "avifdec");
    // A user name in another alphabet puts letters like these in the temporary folder's path.
    var work = Directory.CreateDirectory(Path.Combine(_files.Directory, "Łukasz 画像")).FullName;
    var settings = new OptimizerSettings();

    async Task<CandidateSet> Run(IFormatOptimizer optimizer, string fixture)
    {
      var input = Path.Combine(work, "input" + Path.GetExtension(fixture));
      File.Copy(TestFiles.FixturePath(fixture), input, overwrite: true);
      return await optimizer.CreateCandidatesAsync(new OptimizationContext(input, work, settings), TestContext.Current.CancellationToken);
    }

    Assert.All((await Run(new JpegOptimizer(_tools), "photo.jpg")).Candidates, c => Assert.True(new FileInfo(c.Path).Length > 0));
    Assert.All((await Run(new GifOptimizer(_tools), "animation.gif")).Candidates, c => Assert.True(new FileInfo(c.Path).Length > 0));
    Assert.NotEmpty((await Run(new AvifOptimizer(_tools), "lossless.avif")).Candidates);
  }
}
