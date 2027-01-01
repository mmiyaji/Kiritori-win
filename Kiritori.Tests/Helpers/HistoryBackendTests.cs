using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Kiritori.Helpers;
using Kiritori.Services.History;
using Xunit;

namespace Kiritori.Tests
{
    public class HistoryBackendTests
    {
        [Fact]
        public async Task BurstUsesOneWorkerAndDropsEvictedPendingMetadata()
        {
            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var processed = new List<int>();
            int concurrent = 0, peak = 0;
            using (var queue = new HistoryWorkQueue<int>(4, async item =>
            {
                int count = Interlocked.Increment(ref concurrent);
                peak = Math.Max(peak, count);
                entered.TrySetResult(true);
                await gate.Task;
                lock (processed) processed.Add(item);
                Interlocked.Decrement(ref concurrent);
            }))
            {
                queue.Enqueue(0);
                await entered.Task;
                for (int i = 1; i <= 20; i++) queue.Enqueue(i);
                queue.Enqueue(20); // duplicate pending
                queue.Enqueue(0); // duplicate in-flight
                Assert.Equal(4, queue.PendingCount);
                queue.Remove(18);
                Assert.Equal(3, queue.PendingCount);
                gate.TrySetResult(true);
                await queue.WhenIdle();
                Assert.Equal(1, peak);
                Assert.Equal(new[] { 0, 17, 19, 20 }, processed);
            }
        }

        [Fact]
        public async Task WorkFailureDoesNotBlockRemainingQueue()
        {
            int errors = 0;
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (var queue = new HistoryWorkQueue<int>(5, item =>
            {
                if (item == 1) throw new InvalidOperationException("fixture");
                done.TrySetResult(true);
                return Task.CompletedTask;
            }, _ => Interlocked.Increment(ref errors)))
            {
                queue.Enqueue(1);
                queue.Enqueue(2);
                await done.Task;
                await queue.WhenIdle();
                Assert.Equal(1, errors);
            }
        }

        [Fact]
        public void LegacyIndexAndMultilineDescriptionRoundTrip()
        {
            var original = new HistoryIndexRecord { Path = @"C:\Temp\x.png", LoadedAt = new DateTime(2026, 12, 29),
                Width = 3840, Height = 2160, Method = LoadMethod.Capture, Description = "OCR:\t日本語\r\nline2" };
            var encoded = HistoryIndexCodec.Encode(original);
            Assert.Equal(6, encoded.Split('\t').Length);
            Assert.True(HistoryIndexCodec.TryDecode(encoded, out var restored));
            Assert.Equal(original.Description, restored.Description);
            Assert.Equal(original.Path, restored.Path);
            Assert.True(HistoryIndexCodec.TryDecode(string.Join("\t", encoded.Split('\t').Take(5)), out var legacy));
            Assert.Null(legacy.Description);
            Assert.Equal(LoadMethod.Capture, legacy.Method);
            Assert.False(HistoryIndexCodec.TryDecode("C:\\x.png\t9223372036854775807\t1\t1\t1", out _));
            Assert.False(HistoryIndexCodec.TryDecode(string.Join("\t", encoded.Split('\t').Take(5))+"\t!", out _));
        }

        [Fact]
        public void ProtectedIndexMarkerRoundTripsWithoutOcr()
        {
            var row = new HistoryIndexRecord { Path = @"C:\x.png", LoadedAt = DateTime.Today,
                Width = 32, Height = 32, Method = LoadMethod.Capture, RetentionProtected = true };
            var encoded = HistoryIndexCodec.Encode(row);
            Assert.Equal(7, encoded.Split('\t').Length);
            Assert.EndsWith("\t\tprotected", encoded);
            Assert.True(HistoryIndexCodec.TryDecode(encoded, out var restored));
            Assert.True(restored.RetentionProtected);
            Assert.Null(restored.Description);
            Assert.True(HistoryIndexCodec.TryDecode(string.Join("\t", encoded.Split('\t').Take(5)), out var legacy));
            Assert.False(legacy.RetentionProtected);
        }

        [Fact]
        public void UnknownOrMalformedIndexColumnsFailClosed()
        {
            var prefix = @"C:\x.png" + "\t" + DateTime.Today.Ticks;
            Assert.False(HistoryIndexCodec.TryDecode(prefix + "\tbad\t1\t0", out _));
            Assert.False(HistoryIndexCodec.TryDecode(prefix + "\t1\t-1\t0", out _));
            Assert.False(HistoryIndexCodec.TryDecode(prefix + "\t1\t1\t999", out _));
            Assert.False(HistoryIndexCodec.TryDecode(prefix + "\t1\t1\t0\t!bad", out _));
            Assert.False(HistoryIndexCodec.TryDecode(prefix + "\t1\t1\t0\t/w==", out _)); // invalid UTF-8
            Assert.False(HistoryIndexCodec.TryDecode(prefix + "\t1\t1\t0\t\tfuture", out _));
            Assert.False(HistoryIndexCodec.TryDecode(prefix + "\t1\t1\t0\t\tprotected\textra", out _));
        }

        [Fact]
        public void AtomicWritePreservesOldIndexOnReplaceConflictAndCleansTemp()
        {
            var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Kiritori-index-proof-" + Guid.NewGuid().ToString("N") + ".tsv");
            try
            {
                HistoryIndexCodec.WriteAtomic(path, "old");
                using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    Assert.ThrowsAny<IOException>(() => HistoryIndexCodec.WriteAtomic(path, "new"));
                    Assert.Equal("old", File.ReadAllText(path));
                }
                HistoryIndexCodec.WriteAtomic(path, "new");
                Assert.Equal("new", File.ReadAllText(path));
                Assert.Empty(Directory.GetFiles(System.IO.Path.GetDirectoryName(path), System.IO.Path.GetFileName(path)+".*.tmp"));
            }
            finally { File.Delete(path); }
        }
    }
}
