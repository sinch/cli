namespace SinchFunctions
{
    /// <summary>One transcript line for the demo dashboard.</summary>
    /// <param name="Timestamp">When this line was recorded, ISO-8601 UTC.</param>
    /// <param name="Direction">"caller" or "function".</param>
    /// <param name="Text">What was said.</param>
    /// <param name="LatencyMs">
    /// Milliseconds from the caller's <c>text</c>/<c>prompt</c> message arriving to this reply
    /// being sent. Only set on "function"-direction lines that are a direct echo of a caller
    /// turn. The relay protocol carries no timestamp of its own on <c>text</c>/<c>prompt</c>
    /// messages, so there is no second "wire latency" number to report here.
    /// </param>
    public record TranscriptLine(string Timestamp, string Direction, string Text, int? LatencyMs);

    /// <summary>One tracked call's transcript, with its average echo latency.</summary>
    public record CallTranscript(string CallId, double? AvgLatencyMs, List<TranscriptLine> Lines);

    /// <summary>In-memory transcript, keyed by callId, capped to the most recent lines and calls.</summary>
    public class TranscriptStore
    {
        private const int MaxLinesPerCall = 50;
        private const int MaxTrackedCalls = 20;

        private readonly object _lock = new();
        private readonly Dictionary<string, List<TranscriptLine>> _calls = new();
        private readonly List<string> _callOrder = new();

        public void Record(string callId, TranscriptLine line)
        {
            lock (_lock)
            {
                if (!_calls.TryGetValue(callId, out var lines))
                {
                    if (_callOrder.Count >= MaxTrackedCalls)
                    {
                        var oldest = _callOrder[0];
                        _callOrder.RemoveAt(0);
                        _calls.Remove(oldest);
                    }

                    lines = new List<TranscriptLine>();
                    _calls[callId] = lines;
                    _callOrder.Add(callId);
                }

                lines.Add(line);
                if (lines.Count > MaxLinesPerCall)
                {
                    lines.RemoveAt(0);
                }
            }
        }

        /// <summary>Snapshot of all tracked calls, newest call first.</summary>
        public List<CallTranscript> Snapshot()
        {
            lock (_lock)
            {
                var result = new List<CallTranscript>();
                for (var i = _callOrder.Count - 1; i >= 0; i--)
                {
                    var callId = _callOrder[i];
                    var lines = new List<TranscriptLine>(_calls[callId]);
                    double? avg = lines.Any(l => l.LatencyMs.HasValue)
                        ? lines.Where(l => l.LatencyMs.HasValue).Average(l => l.LatencyMs!.Value)
                        : null;
                    result.Add(new CallTranscript(callId, avg, lines));
                }

                return result;
            }
        }
    }
}
