namespace NovaDownloader.Core.Engine;

/// <summary>
/// Thrown when resuming a download fails server validator checks (ETag, Last-Modified,
/// or file size changed, or server answered 200 OK instead of 206 Partial Content).
/// </summary>
public sealed class ValidatorMismatchException : InvalidOperationException
{
    public ValidatorMismatchException(string message) : base(message)
    {
    }
}
