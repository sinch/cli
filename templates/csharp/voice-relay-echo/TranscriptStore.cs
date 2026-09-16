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

    /// <summary>
    /// In-memory transcript, keyed by callId. This is a demo, not a store: the last
    /// <see cref="MaxLinesPerCall"/> lines per call and the last <see cref="MaxTrackedCalls"/>
    /// calls are kept, then dropped oldest-first.
    /// </summary>
    internal static class TranscriptStore
    {
        private const int MaxLinesPerCall = 50;
        private const int MaxTrackedCalls = 20;

        private static readonly object Lock = new();
        private static readonly Dictionary<string, List<TranscriptLine>> Calls = new();
        private static readonly List<string> CallOrder = new();

        public static void Record(string callId, TranscriptLine line)
        {
            lock (Lock)
            {
                if (!Calls.TryGetValue(callId, out var lines))
                {
                    if (CallOrder.Count >= MaxTrackedCalls)
                    {
                        var oldest = CallOrder[0];
                        CallOrder.RemoveAt(0);
                        Calls.Remove(oldest);
                    }

                    lines = new List<TranscriptLine>();
                    Calls[callId] = lines;
                    CallOrder.Add(callId);
                }

                lines.Add(line);
                if (lines.Count > MaxLinesPerCall)
                {
                    lines.RemoveAt(0);
                }
            }
        }

        /// <summary>Snapshot of all tracked calls, newest call first.</summary>
        public static List<CallTranscript> Snapshot()
        {
            lock (Lock)
            {
                var result = new List<CallTranscript>();
                for (var i = CallOrder.Count - 1; i >= 0; i--)
                {
                    var callId = CallOrder[i];
                    var lines = new List<TranscriptLine>(Calls[callId]);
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
