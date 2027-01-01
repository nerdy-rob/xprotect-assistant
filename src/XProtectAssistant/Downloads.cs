namespace XProtectAssistant;

/// <summary>The part the model download and the app update share.</summary>
internal static class Downloads
{
    public const string Interrupted = "The download was interrupted. Start it again and it goes on from where it stopped.";

    /// <summary>Writes a web answer to a file. Throws an IOException when nothing arrives for a minute.</summary>
    public static async Task CopyAsync(Stream body, Stream file, Action<int> arrived, CancellationToken ct, string interrupted = Interrupted)
    {
        var buffer = new byte[1 << 17];
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            while (true)
            {
                stall.CancelAfter(TimeSpan.FromSeconds(60));
                var n = await body.ReadAsync(buffer, stall.Token);
                if (n == 0) return;
                await file.WriteAsync(buffer.AsMemory(0, n), ct);
                arrived(n);
            }
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is IOException or HttpRequestException or OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();
            throw new IOException(interrupted, e);
        }
    }
}
