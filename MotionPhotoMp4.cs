using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

// Repack FFmpeg's non-fragmented output into the chunk layout used by Android Motion Photos.
internal static class MotionPhotoMp4
{
    public static void Repack(string inputPath, string outputPath, CancellationToken cancellation)
    {
        using (var input = File.OpenRead(inputPath))
        using (var output = File.Create(outputPath))
        {
            Box movie = ReadMovie(input);
            var tracks = movie.Children.Where(box => box.Type == "trak").Select(box => new Track(box)).ToList();
            if (tracks.Count(track => track.Kind == "vide") != 1 || tracks.Count > 2 ||
                tracks.Any(track => track.Kind != "vide" && track.Kind != "soun"))
                throw new InvalidDataException("无法封装此动态照片的视频和音频轨道。");
            tracks = tracks.OrderBy(track => track.Kind == "soun" ? 0 : 1).ToList();

            new Box("ftyp", Encoding.ASCII.GetBytes("mp42\0\0\0\0isommp42")).Write(output);
            long mediaStart = output.Position;
            WriteInt(output, 1, 4);
            WriteType(output, "mdat");
            WriteInt(output, 0, 8);
            var buffer = new byte[128 * 1024];
            for (long second = 1; tracks.Any(track => track.HasSamples); second++)
                foreach (Track track in tracks)
                    track.CopyChunk(second, input, output, buffer, cancellation);

            long mediaEnd = output.Position;
            output.Position = mediaStart + 8;
            WriteInt(output, mediaEnd - mediaStart, 8);
            output.Position = mediaEnd;
            foreach (Track track in tracks)
                track.Finish();
            movie.Children.RemoveAll(box => box.Type == "udta");
            WriteMovieDates(movie.Get("mvhd").Data);
            if (!movie.Children.Any(box => box.Type == "meta"))
                movie.Children.Insert(movie.Children.FindIndex(box => box.Type == "mvhd") + 1, CreateMotionPhotoMetadata());
            movie.Write(output);
        }
    }

    private static void WriteMovieDates(byte[] header)
    {
        // ISO BMFF stores movie dates as seconds since 1904-01-01 UTC.
        int width = header[0] == 0 ? 4 : 8;
        long now = (long)(DateTime.UtcNow - new DateTime(1904, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        if (width == 4 && now > uint.MaxValue) return;
        using (var output = new MemoryStream(header, true))
        {
            for (int offset = 4; offset <= 4 + width; offset += width)
            {
                if (ReadInt(header, offset, width) != 0) continue;
                output.Position = offset;
                WriteInt(output, now, width);
            }
        }
    }

    private static Box CreateMotionPhotoMetadata()
    {
        // These are the movie-level compatibility tags shared by the successful reference files.
        var handler = new Box("hdlr", Payload(stream =>
        {
            WriteInt(stream, 0, 8);
            WriteType(stream, "mdta");
            WriteInt(stream, 0, 8);
            WriteInt(stream, 0, 5);
        }));
        var keys = new Box("keys", Payload(stream =>
        {
            WriteInt(stream, 0, 4);
            WriteInt(stream, 2, 4);
            new Box("mdta", Encoding.ASCII.GetBytes("com.android.version")).Write(stream);
            new Box("mdta", Encoding.ASCII.GetBytes("com.video.file.type")).Write(stream);
        }));
        var values = new Box("ilst", new List<Box>
        {
            MetadataItem(1, 1, Encoding.ASCII.GetBytes("16")),
            MetadataItem(2, 67, new byte[4])
        });
        return new Box("meta", new List<Box> { handler, keys, values });
    }

    private static Box MetadataItem(int index, int type, byte[] value)
    {
        var data = new Box("data", Payload(stream =>
        {
            WriteInt(stream, type, 4);
            WriteInt(stream, 0, 4);
            stream.Write(value, 0, value.Length);
        }));
        return new Box("\0\0\0" + (char)index, new List<Box> { data });
    }

    private static byte[] Payload(Action<Stream> write)
    {
        using (var buffer = new MemoryStream())
        {
            write(buffer);
            return buffer.ToArray();
        }
    }

    private static Box ReadMovie(Stream input)
    {
        while (input.Position < input.Length)
        {
            string type;
            long size = ReadHeader(input, out type);
            long end = input.Position + size;
            if (type == "moov")
                return ReadTree(input, type, end);
            input.Position = end;
        }
        throw new InvalidDataException("MP4 缺少影片索引。");
    }

    private static Box ReadTree(Stream stream, string type, long end)
    {
        if (type == "moov" || type == "trak" || type == "mdia" || type == "minf" || type == "stbl")
        {
            var children = new List<Box>();
            while (stream.Position < end)
            {
                string child;
                long size = ReadHeader(stream, out child);
                if (size > end - stream.Position) throw new InvalidDataException("MP4 索引超出盒子边界。");
                children.Add(ReadTree(stream, child, stream.Position + size));
            }
            return new Box(type, children);
        }
        return new Box(type, ReadBytes(stream, checked((int)(end - stream.Position))));
    }

    private static long ReadHeader(Stream stream, out string type)
    {
        long size = ReadInt(stream, 4);
        type = Encoding.ASCII.GetString(ReadBytes(stream, 4));
        long header = 8;
        if (size == 1)
        {
            size = ReadInt(stream, 8);
            header = 16;
        }
        if (size == 0) return stream.Length - stream.Position;
        if (size < header || size - header > stream.Length - stream.Position)
            throw new InvalidDataException("MP4 盒子长度无效。");
        return size - header;
    }

    private sealed class Track
    {
        private readonly Box sampleTable;
        private readonly int[] sizes;
        private readonly long[] positions;
        private readonly long[] decodeTimes;
        private readonly long timescale;
        private readonly List<long> offsets = new List<long>();
        private readonly List<int> counts = new List<int>();
        private int next;

        public readonly string Kind;
        public bool HasSamples { get { return next < sizes.Length; } }

        public Track(Box track)
        {
            Box media = track.Get("mdia");
            byte[] handler = media.Get("hdlr").Data;
            Kind = Encoding.ASCII.GetString(handler, 8, 4);
            byte[] clock = media.Get("mdhd").Data;
            timescale = ReadInt(clock, clock[0] == 0 ? 12 : 20, 4);
            if (timescale <= 0) throw new InvalidDataException("MP4 轨道时间单位无效。");
            sampleTable = media.Get("minf").Get("stbl");
            byte[] sizeTable = sampleTable.Get("stsz").Data;
            int fixedSize = Count(sizeTable, 4);
            sizes = new int[Count(sizeTable, 8)];
            for (int i = 0; i < sizes.Length; i++)
                sizes[i] = fixedSize > 0 ? fixedSize : Count(sizeTable, 12 + i * 4);
            positions = ReadPositions();
            decodeTimes = ReadDecodeTimes();
            if (Kind == "vide")
                track.Children.RemoveAll(box => IsIdentityVideoEdit(box, track));
        }

        private long[] ReadPositions()
        {
            byte[] map = sampleTable.Get("stsc").Data;
            Box table = sampleTable.Children.Single(box => box.Type == "stco" || box.Type == "co64");
            int width = table.Type == "co64" ? 8 : 4;
            int chunkCount = Count(table.Data, 4), mapCount = Count(map, 4);
            int index = 0, row = 0;
            var result = new long[sizes.Length];
            for (int chunk = 1; chunk <= chunkCount; chunk++)
            {
                while (row + 1 < mapCount && Count(map, 8 + (row + 1) * 12) <= chunk) row++;
                if (Count(map, 16 + row * 12) != 1) throw new InvalidDataException("MP4 使用了多种样本描述。");
                long position = ReadInt(table.Data, 8 + (chunk - 1) * width, width);
                int samples = Count(map, 12 + row * 12);
                for (int i = 0; i < samples; i++, index++)
                {
                    result[index] = position;
                    position += sizes[index];
                }
            }
            if (index != sizes.Length) throw new InvalidDataException("MP4 样本位置表不完整。");
            return result;
        }

        private long[] ReadDecodeTimes()
        {
            byte[] table = sampleTable.Get("stts").Data;
            var result = new long[sizes.Length];
            long time = 0;
            int index = 0, rows = Count(table, 4);
            for (int row = 0; row < rows; row++)
            {
                int count = Count(table, 8 + row * 8);
                long duration = ReadInt(table, 12 + row * 8, 4);
                for (int i = 0; i < count; i++, index++)
                {
                    result[index] = time;
                    time += duration;
                }
            }
            if (index != sizes.Length) throw new InvalidDataException("MP4 样本时间表不完整。");
            return result;
        }

        public void CopyChunk(long second, Stream input, Stream output, byte[] buffer, CancellationToken cancellation)
        {
            int first = next;
            long offset = output.Position;
            long end = second * timescale;
            while (HasSamples && decodeTimes[next] < end)
            {
                cancellation.ThrowIfCancellationRequested();
                int remaining = sizes[next];
                if (positions[next] < 0 || positions[next] > input.Length - remaining)
                    throw new InvalidDataException("MP4 样本位置无效。");
                input.Position = positions[next++];
                while (remaining > 0)
                {
                    int read = input.Read(buffer, 0, Math.Min(buffer.Length, remaining));
                    if (read == 0) throw new EndOfStreamException();
                    output.Write(buffer, 0, read);
                    remaining -= read;
                }
            }
            if (next > first)
            {
                offsets.Add(offset);
                counts.Add(next - first);
            }
        }

        public void Finish()
        {
            using (var table = new MemoryStream())
            {
                var rows = new List<int>();
                for (int i = 0; i < counts.Count; i++)
                    if (i == 0 || counts[i] != counts[i - 1]) rows.Add(i);
                WriteInt(table, 0, 4);
                WriteInt(table, rows.Count, 4);
                foreach (int row in rows)
                {
                    WriteInt(table, row + 1, 4);
                    WriteInt(table, counts[row], 4);
                    WriteInt(table, 1, 4);
                }
                sampleTable.Get("stsc").Data = table.ToArray();
            }
            using (var table = new MemoryStream())
            {
                WriteInt(table, 0, 4);
                WriteInt(table, offsets.Count, 4);
                foreach (long offset in offsets) WriteInt(table, offset, 8);
                Box index = sampleTable.Children.Single(box => box.Type == "stco" || box.Type == "co64");
                index.Type = "co64";
                index.Data = table.ToArray();
            }
        }

        private static bool IsIdentityVideoEdit(Box box, Box track)
        {
            if (box.Type != "edts" || box.Data.Length != 28) return false;
            byte[] edit = box.Data;
            byte[] header = track.Get("tkhd").Data;
            return header[0] == 0 && ReadInt(edit, 4, 4) == 0x656c7374 && ReadInt(edit, 8, 4) == 0 &&
                ReadInt(edit, 12, 4) == 1 && ReadInt(edit, 16, 4) == ReadInt(header, 20, 4) &&
                ReadInt(edit, 20, 4) == 0 && ReadInt(edit, 24, 4) == 0x10000;
        }
    }

    private sealed class Box
    {
        public string Type;
        public byte[] Data;
        public readonly List<Box> Children;

        public Box(string type, byte[] data) { Type = type; Data = data; }
        public Box(string type, List<Box> children) { Type = type; Children = children; }
        private long Size { get { return 8 + (Children == null ? Data.LongLength : Children.Sum(box => box.Size)); } }

        public Box Get(string type)
        {
            return Children.Single(box => box.Type == type);
        }

        public void Write(Stream stream)
        {
            WriteInt(stream, Size, 4);
            WriteType(stream, Type);
            if (Children == null) stream.Write(Data, 0, Data.Length);
            else foreach (Box child in Children) child.Write(stream);
        }
    }

    private static int Count(byte[] data, int offset) { return checked((int)ReadInt(data, offset, 4)); }
    private static long ReadInt(Stream stream, int length) { return ReadInt(ReadBytes(stream, length), 0, length); }

    private static long ReadInt(byte[] data, int offset, int length)
    {
        long result = 0;
        for (int i = 0; i < length; i++) result = (result << 8) | data[offset + i];
        return result;
    }

    private static byte[] ReadBytes(Stream stream, int length)
    {
        var bytes = new byte[length];
        int filled = 0;
        while (filled < length)
        {
            int read = stream.Read(bytes, filled, length - filled);
            if (read == 0) throw new EndOfStreamException();
            filled += read;
        }
        return bytes;
    }

    private static void WriteInt(Stream stream, long value, int length)
    {
        if (length < 1 || length > 8) throw new ArgumentOutOfRangeException("length");
        for (int shift = (length - 1) * 8; shift >= 0; shift -= 8) stream.WriteByte((byte)(value >> shift));
    }

    private static void WriteType(Stream stream, string type)
    {
        byte[] data = Encoding.ASCII.GetBytes(type);
        stream.Write(data, 0, data.Length);
    }
}
