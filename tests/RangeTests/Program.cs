using System;
using System.Linq;
using DepotDownloader;

var chunks = new[] { (Offset: 8UL, Bytes: new byte[] { 8, 9, 10, 11 }),
    (Offset: 0UL, Bytes: new byte[] { 0, 1, 2, 3 }),
    (Offset: 4UL, Bytes: new byte[] { 4, 5, 6, 7 }) };

void Check(ulong offset, ulong length, int chunkCount)
{
    var range = new FileRange("source.bin", offset, length, "range.bin");
    var slices = range.SelectChunks(12, chunks, c => c.Offset, c => (ulong)c.Bytes.Length);
    var actual = slices.SelectMany(s => s.Chunk.Bytes.Skip(s.Skip).Take(s.Count)).ToArray();
    if (slices.Count != chunkCount || !actual.SequenceEqual(Enumerable.Range((int)offset, (int)length).Select(x => (byte)x)))
    {
        throw new Exception($"Incorrect result for {offset}+{length}.");
    }
}

void Reject(ulong offset, ulong length, (ulong Offset, byte[] Bytes)[] source)
{
    try
    {
        new FileRange("source.bin", offset, length, "range.bin").SelectChunks(12, source, c => c.Offset, c => (ulong)c.Bytes.Length);
    }
    catch (ArgumentException)
    {
        return;
    }

    throw new Exception($"Invalid range/chunks accepted: {offset}+{length}.");
}

Check(1, 2, 1); // within a chunk
Check(4, 4, 1); // exact chunk boundaries
Check(3, 6, 3); // includes part of the first and last chunk
Check(11, 1, 1); // last byte of the file
Check(0, 12, 3);
Reject(0, 0, chunks);
Reject(11, 2, chunks);
Reject(ulong.MaxValue, 2, chunks);
Reject(0, 12, new[] { chunks[0], chunks[1] }); // missing middle
Reject(0, 12, chunks.Append(chunks[1]).ToArray()); // overlap
Console.WriteLine("All 10 range-selection checks passed.");
