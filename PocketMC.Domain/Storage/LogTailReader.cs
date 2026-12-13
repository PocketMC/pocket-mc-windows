using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace PocketMC.Domain.Storage;

/// <summary>
/// Reads only the trailing lines of a (potentially large) log file without
/// materializing the whole file into memory. Used in place of
/// <c>File.ReadLines(path).TakeLast(n)</c>, which otherwise allocates the
/// entire file for every call.
/// </summary>
public static class LogTailReader
{
    private const int InitialChunkBytes = 64 * 1024;
    private const int MaxChunkBytes = 8 * 1024 * 1024;

    /// <summary>
    /// Returns the last <paramref name="maxLines"/> lines of the file, oldest
    /// first. A missing or empty file returns an empty list. The file is opened
    /// with <see cref="FileShare.ReadWrite"/> so a process that still has the
    /// log open (e.g. a running agent) does not block the read.
    /// </summary>
    public static IReadOnlyList<string> ReadTailLines(string path, int maxLines)
    {
        if (maxLines <= 0 || string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return Array.Empty<string>();
        }

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        long totalLength = stream.Length;
        if (totalLength == 0)
        {
            return Array.Empty<string>();
        }

        int chunkSize = (int)Math.Min(InitialChunkBytes, totalLength);
        while (true)
        {
            long readFrom = totalLength - chunkSize;
            stream.Seek(readFrom, SeekOrigin.Begin);

            byte[] buffer = new byte[chunkSize];
            int bytesRead = ReadFully(stream, buffer, chunkSize);
            string tail = Encoding.UTF8.GetString(buffer, 0, bytesRead);

            bool atStartOfFile = readFrom == 0;
            string[] parts = tail.Split('\n');
            int partCount = parts.Length;
            if (partCount > 0 && parts[partCount - 1].Length == 0)
            {
                partCount--; // trailing newline produces an empty final piece
            }

            // The first piece is a complete line only when we reached the start of the file;
            // otherwise it is a partial line that must be dropped.
            int firstFull = atStartOfFile ? 0 : 1;
            var candidate = new List<string>(Math.Max(0, partCount - firstFull));
            for (int i = partCount - 1; i >= firstFull; i--)
            {
                string line = parts[i];
                if (line.EndsWith('\r'))
                {
                    line = line[..^1];
                }
                candidate.Add(line);
                if (candidate.Count >= maxLines)
                {
                    break;
                }
            }

            if (candidate.Count >= maxLines || atStartOfFile)
            {
                candidate.Reverse(); // newest-first -> oldest-first
                return candidate;
            }

            chunkSize = (int)Math.Min(totalLength, Math.Min((long)chunkSize * 2, MaxChunkBytes));
        }
    }

    private static int ReadFully(FileStream stream, byte[] buffer, int count)
    {
        int read = 0;
        while (read < count)
        {
            int n = stream.Read(buffer, read, count - read);
            if (n == 0)
            {
                break;
            }
            read += n;
        }
        return read;
    }
}
