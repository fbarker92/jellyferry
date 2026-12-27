namespace Jellyferry.FakeDebrid;

public enum FaultKind
{
    /// <summary>Cut the connection.</summary>
    Drop,

    /// <summary>Cut the connection and make every link given out so far dead.</summary>
    Expire,

    /// <summary>Keep the connection open but send nothing more.</summary>
    Stall,

    /// <summary>Answer with a normal web page instead of the file.</summary>
    WebPage,

    /// <summary>Ignore the range and send the whole file.</summary>
    IgnoreRange
}

/// <summary>Something that goes wrong with one download.</summary>
public sealed record DownloadFault(FaultKind Kind, long AfterBytes = 0);
