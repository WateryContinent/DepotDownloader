// This file is subject to the terms and conditions defined
// in file 'LICENSE', which is part of this source code package.

using System;
using System.Collections.Generic;
using System.Linq;

namespace DepotDownloader
{
    // Byte offsets and lengths refer to the decompressed file, not the CDN chunks.
    sealed record FileRange(string FileName, ulong Offset, ulong Length, string OutputName)
    {
        public record Slice<T>(T Chunk, int Skip, int Count);

        public List<Slice<T>> SelectChunks<T>(ulong fileSize, IEnumerable<T> chunks, Func<T, ulong> offset, Func<T, ulong> length)
        {
            if (Length == 0 || Offset > fileSize || Length > fileSize - Offset)
            {
                throw new ArgumentException("Requested byte range is outside the file.");
            }

            var end = Offset + Length;
            var cursor = Offset;
            var result = new List<Slice<T>>();

            foreach (var chunk in chunks.OrderBy(offset))
            {
                var start = offset(chunk);
                var size = length(chunk);
                if (start > fileSize || size > fileSize - start)
                {
                    throw new ArgumentException("Manifest chunk is outside the file.");
                }

                var chunkEnd = start + size;
                var firstByte = Math.Max(start, Offset);
                var lastByte = Math.Min(chunkEnd, end);
                if (lastByte <= firstByte)
                {
                    continue;
                }

                // No gaps or duplicate coverage: a partial file must not look complete.
                if (firstByte != cursor || size > int.MaxValue)
                {
                    throw new ArgumentException("Manifest chunks do not cover the requested range exactly.");
                }

                result.Add(new Slice<T>(chunk, (int)(firstByte - start), (int)(lastByte - firstByte)));
                cursor = lastByte;
            }

            if (cursor != end)
            {
                throw new ArgumentException("Manifest is missing chunks in the requested range.");
            }

            return result;
        }
    }
}
