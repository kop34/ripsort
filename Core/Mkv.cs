using System;
using System.IO;

/// <summary>
/// Reads a Matroska file's duration from its header (Segment → Info → Duration × TimecodeScale), so runtimes do not
/// depend on the OS: Windows Explorer's property handler, Spotlight and the like.
/// </summary>
public static class Mkv
{
    private const long EbmlHeader = 0x1A45DFA3, Segment = 0x18538067, Info = 0x1549A966, Cluster = 0x1F43B675,
        TimecodeScale = 0x2AD7B1, Duration = 0x4489;

    /// <summary>The duration, or zero when the file cannot be read or has none.</summary>
    public static TimeSpan ReadDuration(string path)
    {
        try
        {
            using (var stream = File.OpenRead(path)) return ReadDuration(stream);
        }
        catch (IOException) { return TimeSpan.Zero; }
        catch (UnauthorizedAccessException) { return TimeSpan.Zero; }
    }

    public static TimeSpan ReadDuration(Stream stream)
    {
        if (ReadId(stream) != EbmlHeader) return TimeSpan.Zero;
        long size = ReadSize(stream);
        if (size < 0) return TimeSpan.Zero;
        stream.Seek(size, SeekOrigin.Current);
        if (ReadId(stream) != Segment) return TimeSpan.Zero;
        size = ReadSize(stream);
        // A segment still being written has an unknown size; it runs to the end of the file.
        long end = size < 0 ? stream.Length : Math.Min(stream.Length, stream.Position + size);
        while (stream.Position < end)
        {
            long id = ReadId(stream);
            size = ReadSize(stream);
            if (id < 0 || size < 0 || id == Cluster) return TimeSpan.Zero;
            if (id == Info) return ReadInfo(stream, stream.Position + size);
            stream.Seek(size, SeekOrigin.Current);
        }
        return TimeSpan.Zero;
    }

    private static TimeSpan ReadInfo(Stream stream, long end)
    {
        double scale = 1000000, duration = 0;
        while (stream.Position < end)
        {
            long id = ReadId(stream);
            long size = ReadSize(stream);
            if (id < 0 || size < 0) return TimeSpan.Zero;
            if ((id != TimecodeScale && id != Duration) || size > 8)
            {
                stream.Seek(size, SeekOrigin.Current);
                continue;
            }
            var bytes = new byte[size];
            if (stream.Read(bytes, 0, bytes.Length) != bytes.Length) return TimeSpan.Zero;
            if (BitConverter.IsLittleEndian) Array.Reverse(bytes);
            if (id == TimecodeScale)
            {
                ulong value = 0;
                for (int i = bytes.Length - 1; i >= 0; i--) value = value << 8 | bytes[i];
                scale = value;
            }
            else if (id == Duration && size == 4) duration = BitConverter.ToSingle(bytes, 0);
            else if (id == Duration && size == 8) duration = BitConverter.ToDouble(bytes, 0);
        }
        // Duration counts TimecodeScale nanoseconds; a tick is 100 nanoseconds.
        double ticks = duration * scale / 100;
        return ticks > 0 && ticks < TimeSpan.MaxValue.Ticks ? TimeSpan.FromTicks((long)ticks) : TimeSpan.Zero;
    }

    /// <summary>An element ID with its length marker kept, or -1 at the end of the file or on a bad ID.</summary>
    private static long ReadId(Stream stream)
    {
        int first = stream.ReadByte();
        if (first <= 0) return -1;
        int length = 1;
        while (length <= 4 && (first & (0x80 >> (length - 1))) == 0) length++;
        if (length > 4) return -1;
        long id = first;
        for (int i = 1; i < length; i++)
        {
            int next = stream.ReadByte();
            if (next < 0) return -1;
            id = id << 8 | (uint)next;
        }
        return id;
    }

    /// <summary>An element's data size, or -1 when it is unknown, malformed or past the end of the file.</summary>
    private static long ReadSize(Stream stream)
    {
        int first = stream.ReadByte();
        if (first <= 0) return -1;
        int length = 1;
        while ((first & (0x80 >> (length - 1))) == 0) length++;
        long value = first & (0xFF >> length);
        bool unknown = value == (0xFF >> length);
        for (int i = 1; i < length; i++)
        {
            int next = stream.ReadByte();
            if (next < 0) return -1;
            value = value << 8 | (uint)next;
            unknown &= next == 0xFF;
        }
        return unknown ? -1 : value;
    }
}
