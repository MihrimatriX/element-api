namespace Element.Science.Http;

/// <summary>
/// What one process carries at a time, whoever asks. Sized for the 512 MB container of docker-compose.yml: with everything
/// here and every connection in use the site takes about 450 MB and the API alone 360 MB. Too many or too slow readers are refused
/// and never end the process.
/// </summary>
public sealed record ServiceCapacity
{
    /// <summary>Requests that may be open at once. Far more than the 40 the gateway allows one address.</summary>
    public int OpenRequests { get; init; } = 400;

    /// <summary>
    /// How long a reader may take for what is left in the send buffer (64 KB) after everything has been written. Together with
    /// Kestrel's minimum rate for the part before that, a reader needs about 4 KB a second on average.
    /// </summary>
    public TimeSpan TimeToTakeTheRest { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>Memory for finished answers above <see cref="FinishedAnswers.SmallAnswer"/>, both those being sent and those kept for the next caller.</summary>
    public long AnswerBytes { get; init; } = 96 * 1024 * 1024;

    /// <summary>How long a request may wait for its turn to be built. In a rush that lasts longer it is better to say no than to say nothing.</summary>
    public TimeSpan LongestWait { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Answers that are written and compressed at once. More would not be faster, only hold more memory.</summary>
    public int Builders { get; init; } = Math.Min(Environment.ProcessorCount, 4);
}
