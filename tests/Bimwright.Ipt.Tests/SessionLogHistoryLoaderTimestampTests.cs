using System.Globalization;
using Bimwright.Ipt.Shared.Logging;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Tests;

// rvt-mcp parity (8d6f9c99): journal timestamps are read as the stored ISO 8601 text, so
// sub-second order and explicit offsets survive under any current culture.
public sealed class SessionLogHistoryLoaderTimestampTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ipt-history-ts-" + Guid.NewGuid().ToString("N"));

    public SessionLogHistoryLoaderTimestampTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Theory]
    [InlineData("en-GB")]
    [InlineData("he-IL")]
    [InlineData("vi-VN")]
    public void LoadPastSessions_keeps_sub_second_time_and_offsets_under_a_day_first_culture(string culture)
    {
        var t1 = "2026-12-03T10:00:00.1000000+02:00";
        var t2 = "2026-12-03T10:00:00.9000000Z";
        File.WriteAllLines(Path.Combine(_dir, "mcp-calls.jsonl"), new[]
        {
            Line("first_call", t1),
            Line("second_call", t2),
        });

        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo(culture);
            var entries = SessionLogHistoryLoader.LoadPastSessions(_dir, "current", liveSessionCount: 0);

            Assert.Equal(new[] { "first_call", "second_call" }, entries.Select(e => e.ToolName).ToArray());
            Assert.Equal(DateTimeOffset.Parse(t1, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).LocalDateTime, entries[0].Timestamp);
            Assert.Equal(DateTimeOffset.Parse(t2, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).LocalDateTime, entries[1].Timestamp);
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    private static string Line(string tool, string timestamp) => new JObject
    {
        ["session_id"] = "past",
        ["tool"] = tool,
        ["timestamp"] = timestamp,
        ["success"] = true,
    }.ToString(Newtonsoft.Json.Formatting.None);
}
