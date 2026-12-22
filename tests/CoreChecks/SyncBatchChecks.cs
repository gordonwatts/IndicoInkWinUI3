using System.Diagnostics;
using IndicoInk.Core;

internal static class SyncBatchChecks
{
    private static SyncFile[] Files(int count) => Enumerable.Range(1, count)
        .Select(i => new SyncFile(new Guid(i, 0, 0, new byte[8]), i == 1)).ToArray();

    internal static void Run(Action<bool, string> check)
    {
        var files = Files(11);
        void Expect(int count, int? cursor, params int[] expected)
        {
            var queue = files[..count];
            var result = FolderSync.NextBatch(queue, cursor == null ? null : files[cursor.Value - 1].Id);
            check(result.SequenceEqual(expected.Select(i => files[i - 1]))
                && queue.SequenceEqual(files.Take(count)), $"ordered batch of {count} after {cursor?.ToString() ?? "start"}");
        }
        Expect(0, null);
        Expect(0, 1);
        Expect(1, null, 1);
        Expect(1, 1, 1);
        Expect(8, null, 1, 2, 3, 4, 5, 6, 7, 8);
        Expect(8, 4, 5, 6, 7, 8, 1, 2, 3, 4);
        Expect(8, 8, 1, 2, 3, 4, 5, 6, 7, 8);
        Expect(9, 10, 1, 2, 3, 4, 5, 6, 7, 8);
        Expect(9, 4, 5, 6, 7, 8, 9, 1, 2, 3);
        Expect(9, 9, 1, 2, 3, 4, 5, 6, 7, 8);

        var pending = files[..9];
        Guid? last = null;
        void Attempt(params int[] expected)
        {
            var batch = FolderSync.NextBatch(pending, last);
            check(batch.SequenceEqual(expected.Select(i => files[i - 1])), "retry batch " + string.Join(", ", expected));
            last = batch[^1].Id;
            // The first eight files keep failing. Only successful reads leave the queue.
            var received = batch.Except(files.Take(8));
            pending = pending.Except(received).ToArray();
        }
        Attempt(1, 2, 3, 4, 5, 6, 7, 8);
        Attempt(9, 1, 2, 3, 4, 5, 6, 7);
        pending = [.. pending, files[9], files[10]];
        Attempt(8, 10, 11, 1, 2, 3, 4, 5);
        Attempt(6, 7, 8, 1, 2, 3, 4, 5);
        pending = [.. pending.Where(f => f.Id != last), files[8]];
        Attempt(1, 2, 3, 4, 6, 7, 8, 9);
        Attempt(1, 2, 3, 4, 6, 7, 8);

        var backlog = Files(8000);
        last = null;
        for (var turn = 1; turn <= 1000; turn++)
        {
            var batch = FolderSync.NextBatch(backlog, last);
            if (!batch.SequenceEqual(backlog.AsSpan((turn - 1) * 8, 8)))
                throw new Exception($"Unexpected backlog batch {turn}.");
            last = batch[^1].Id;
        }
        check(last == backlog[^1].Id, "a healthy file behind 7,999 failures gets a turn on batch 1,000");
    }

    // Opt-in, no timing assertions. Compare the pre-extraction expression with the same
    // mid-queue cursor and no file I/O, database, discovery, worker startup or timers.
    internal static void Benchmark()
    {
        static SyncFile[] Before(SyncFile[] pending, Guid? last)
        {
            var index = Array.FindIndex(pending, f => f.Id == last);
            return pending.Skip(index + 1).Concat(pending.Take(index + 1)).Take(8).ToArray();
        }
        foreach (int count in new[] { 8, 8000 })
        {
            var files = Files(count);
            Guid? cursor = files[count / 2 - 1].Id;
            if (!Before(files, cursor).SequenceEqual(FolderSync.NextBatch(files, cursor)))
                throw new Exception("Benchmark inputs produced different batches.");
            Measure("before", () => Before(files, cursor));
            Measure("after", () => FolderSync.NextBatch(files, cursor));
            void Measure(string name, Func<SyncFile[]> select)
            {
                const int iterations = 20_000;
                for (int i = 0; i < iterations; i++)
                    select();
                var times = new double[7];
                long bytes = 0;
                for (int round = 0; round < times.Length; round++)
                {
                    var initial = GC.GetAllocatedBytesForCurrentThread();
                    var start = Stopwatch.GetTimestamp();
                    for (int i = 0; i < iterations; i++)
                        select();
                    times[round] = Stopwatch.GetElapsedTime(start).TotalNanoseconds / iterations;
                    bytes += GC.GetAllocatedBytesForCurrentThread() - initial;
                }
                Array.Sort(times);
                Console.WriteLine($"{count} {name}: {times[3]:F1} ns, {bytes / times.Length / iterations} B per batch");
            }
        }
    }
}
