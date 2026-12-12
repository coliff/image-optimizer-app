namespace ImageOptimizer.Core.Tests;

/// <summary>
/// Stand-in for the app's WPF pixel check, which can't run here: PNG, JPEG and icon candidates are taken as
/// identical, as their lossless tools promise. The other formats still go to their real checks.
/// </summary>
internal sealed class TrustingBitmapVerifier : IPixelVerifier
{
  public Task<VerificationResult> VerifyAsync(ImageFormat format, string originalPath, string candidatePath, string workDirectory, CancellationToken cancellationToken) =>
      Task.FromResult(format is ImageFormat.Png or ImageFormat.Jpeg or ImageFormat.Ico ? VerificationResult.Identical : VerificationResult.NotSupported);
}
