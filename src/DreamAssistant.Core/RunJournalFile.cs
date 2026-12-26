using System.Text.Json;

namespace DreamAssistant.Core;

// The reader's byte ceiling also applies to the complete replacement file.
// Retain a newest-first prefix of whole records. Never cut a JSON object in half.
internal static class RunJournalFile
{
    internal const int ExecutionLimit = 32 * 1024 * 1024;
    internal const int PhaseLimit = 8 * 1024 * 1024;
    private static readonly JsonSerializerOptions Compact = new(JsonFormat.Options) { WriteIndented = false };

    private sealed class Full : IOException { }
    private sealed class LimitedStream(string name, long limit)
        : FileStream(name, FileMode.CreateNew, FileAccess.Write, FileShare.None)
    {
        public bool Closing { get; set; }
        private void Reserve(int n)
        {
            if (Position + n > limit + (Closing ? 1 : 0)) throw new Full();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            Reserve(count);
            base.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Reserve(buffer.Length);
            base.Write(buffer);
        }
    }

    internal static void Write<T>(string path, IEnumerable<T> latest, int limit, Func<T,T>? condense = null)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new LimitedStream(temp, limit - 1))
            {
                file.WriteByte((byte)'[');
                int kept = 0;
                foreach (T row in latest.Take(100))
                {
                    long start = file.Position;
                    try
                    {
                        if (kept != 0) file.WriteByte((byte)',');
                        JsonSerializer.Serialize(file, row, Compact);
                    }
                    catch (Full)
                    {
                        file.SetLength(start);
                        file.Position = start;
                        if (kept != 0) break;
                        if (condense is null) throw new InvalidDataException("本次记录过大，保留上次完整记录。");
                        JsonSerializer.Serialize(file, condense(row), Compact);
                    }
                    kept++;
                }
                if (kept == 0) throw new InvalidDataException("缺少本次运行记录。");
                file.Closing = true;
                file.WriteByte((byte)']');
                if (file.Position > limit) throw new InvalidDataException("记录过大，保留上次完整记录。");
            }
            File.Move(temp, path, true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    // Only invoked if a single batch exceeds 32 MiB. Preserve the full batch
    // total, all step identities, costs, outcomes and latest item details.
    internal static DungeonExecutionRecord Summarize(DungeonExecutionRecord row)
    {
        int remaining = 8192;
        var tasks = row.Tasks.ToArray();
        for (int i=tasks.Length-1; i>=0; --i)
        {
            if (tasks[i].DailySteps is not { } daily) continue;
            var steps = daily.ToArray();
            for (int j=steps.Length-1; j>=0; --j)
            {
                var step = steps[j];
                int count = (step.Rewards?.Count ?? 0) + (step.QuestReceipt?.Items?.Count ?? 0);
                if (count <= remaining) { remaining -= count; continue; }
                remaining = 0;
                steps[j] = step with {
                    Rewards = [],
                    QuestReceipt = step.QuestReceipt is { } receipt ? receipt with { Items=null } : null,
                    HistorySummarized = true
                };
            }
            tasks[i] = tasks[i] with { DailySteps = steps };
        }
        return row with { Tasks = tasks };
    }
}
