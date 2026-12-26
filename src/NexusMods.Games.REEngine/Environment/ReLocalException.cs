namespace NexusMods.Games.REEngine;

internal sealed class ReLocalException : IOException
{
    public ReLocalException() : base("Unable to inspect local file") { }
    public ReLocalException(string message) : base(message) { }
    public ReLocalException(string message, int hresult) : base(message, hresult) { }
    public ReLocalException(string message, Exception innerException) : base(message, innerException) { }
    internal ReLocalException(ReEvidenceStatus status) : this() => Status = status;

    internal ReEvidenceStatus Status { get; } = ReEvidenceStatus.Unreadable;

    internal static ReEvidenceStatus Describe(IOException error) => error switch
    {
        ReLocalException local => local.Status,
        FileNotFoundException or DirectoryNotFoundException => ReEvidenceStatus.Missing,
        PathTooLongException => ReEvidenceStatus.UnsafePath,
        _ => ReEvidenceStatus.Unreadable,
    };
}
