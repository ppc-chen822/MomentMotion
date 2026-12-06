using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

internal sealed class VideoInfo
{
    public decimal Duration;
    public int StreamIndex;
    public int Width;
    public int Height;
    public decimal FrameInterval;
    public decimal StartOffset;
}

internal sealed class MotionPhotoSegment
{
    public string FilePath;
    public decimal Start;
    public decimal End;
    public long VideoLength;

    public override string ToString()
    {
        return Path.GetFileName(FilePath);
    }
}

internal sealed class MotionPhotoConverter
{
    private const int AudioSampleRate = 44100;

    // 微信公众号「贴图」的实况图每段上限。实测 3.000 秒可保存，4.000 秒保存时判「实况图异常」。
    public const decimal WeChatSeconds = 3m;
    private static readonly byte[] XiaomiMotionPhoto = Encoding.ASCII.GetBytes(
        "XIAOMI_CUSTOMIZE\0\u0001\u0001{\"9a01\":\"1\",\"8897\":\"1\",\"version\":\"32\"}");
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private readonly string ffmpeg;
    private readonly string ffprobe;

    private MotionPhotoConverter(string ffmpeg, string ffprobe)
    {
        this.ffmpeg = ffmpeg;
        this.ffprobe = ffprobe;
    }

    public static MotionPhotoConverter FromEnvironment()
    {
        return new MotionPhotoConverter(FindTool("ffmpeg.exe"), FindTool("ffprobe.exe"));
    }

    public VideoInfo Inspect(string source, CancellationToken cancellation)
    {
        string json = Run(ffprobe, cancellation, "-v", "error", "-show_streams", "-show_format",
            "-of", "json", Path.GetFullPath(source));
        var parsed = new JavaScriptSerializer().DeserializeObject(json) as Dictionary<string, object>;
        var streams = Get(parsed, "streams") as object[];
        if (streams == null)
            throw new InvalidOperationException("无法读取视频轨道。");

        var video = streams.OfType<Dictionary<string, object>>().FirstOrDefault(stream =>
            Convert.ToString(Get(stream, "codec_type"), Invariant) == "video" &&
            Number(Get(Map(stream, "disposition"), "attached_pic")) == 0);
        if (video == null)
            throw new InvalidOperationException("文件中没有可用的视频轨道。");

        var format = Map(parsed, "format");
        decimal offset = Math.Max(0, Number(Get(video, "start_time")) - Number(Get(format, "start_time")));
        decimal duration = Number(Get(video, "duration"));
        if (duration <= 0)
        {
            var tags = Map(video, "tags");
            TimeSpan taggedDuration;
            if (TimeSpan.TryParse(Convert.ToString(Get(tags, "DURATION"), Invariant), Invariant, out taggedDuration))
                duration = (decimal)taggedDuration.TotalSeconds - Number(Get(video, "start_time"));
        }
        if (duration <= 0)
        {
            duration = Number(Get(format, "duration")) - offset;
        }
        if (duration <= 0)
            throw new InvalidOperationException("无法确定视频时长。");

        string rate = Convert.ToString(Get(video, "avg_frame_rate"), Invariant);
        string[] fraction = rate.Split('/');
        decimal numerator = Number(fraction[0]);
        decimal interval = fraction.Length == 2 && numerator > 0 ? Number(fraction[1]) / numerator : 0;
        return new VideoInfo
        {
            Duration = duration,
            StreamIndex = (int)Number(Get(video, "index")),
            Width = (int)Number(Get(video, "width")),
            Height = (int)Number(Get(video, "height")),
            FrameInterval = interval > 0 ? interval : 0.04m,
            StartOffset = offset
        };
    }

    public static int CountSegments(decimal duration, decimal seconds)
    {
        if (duration <= 0 || seconds <= 0)
            throw new ArgumentOutOfRangeException("seconds");
        return checked((int)Math.Ceiling(duration / seconds));
    }

    public List<MotionPhotoSegment> Export(string source, VideoInfo video, string outputFolder, decimal seconds,
        Action<int, int> progress, CancellationToken cancellation)
    {
        string fullSource = Path.GetFullPath(source);
        string root = Path.GetFullPath(outputFolder);
        Directory.CreateDirectory(root);
        int count = CountSegments(video.Duration, seconds);
        var segments = new List<MotionPhotoSegment>();
        string staging = Path.Combine(root, ".motion-" + Guid.NewGuid().ToString("N"));
        string encoded = Path.Combine(staging, "encoded.mov");
        string clip = Path.Combine(staging, "segment.mp4");
        string cover = Path.Combine(staging, "cover.jpg");
        string prefix = "MVIMG_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", Invariant) + "_";
        Directory.CreateDirectory(staging);

        try
        {
            for (int index = 0; index < count; index++)
            {
                cancellation.ThrowIfCancellationRequested();
                decimal start = index * seconds;
                decimal end = Math.Min(start + seconds, video.Duration);
                Encode(fullSource, video, start, end - start, encoded, clip, cover, cancellation);
                string name = prefix + (index + 1).ToString("D4", Invariant) + "_MP.jpg";
                string stagedFile = Path.Combine(staging, name);
                long videoLength = WriteMotionPhoto(cover, clip, stagedFile, cancellation);
                segments.Add(new MotionPhotoSegment { FilePath = name, Start = start, End = end, VideoLength = videoLength });
                progress(index + 1, count);
            }

            cancellation.ThrowIfCancellationRequested();
            File.Delete(encoded);
            File.Delete(clip);
            File.Delete(cover);
            string stem = Path.GetFileNameWithoutExtension(fullSource).TrimEnd(' ', '.');
            string destination = Commit(staging, root, stem.Length == 0 ? "video" : stem);
            foreach (MotionPhotoSegment segment in segments)
                segment.FilePath = Path.Combine(destination, segment.FilePath);
            return segments;
        }
        finally
        {
            if (Directory.Exists(staging))
                Directory.Delete(staging, true);
        }
    }

    private void Encode(string source, VideoInfo video, decimal start, decimal length, string encoded, string clip,
        string cover, CancellationToken cancellation)
    {
        decimal seek = start + video.StartOffset;
        if (!EncodeClip(source, video, seek, length, encoded, clip, true, cancellation))
        {
            // If the interval starts after the last frame's timestamp, reuse that displayed frame.
            if (start == 0 || length > video.FrameInterval ||
                !EncodeClip(source, video, Math.Max(video.StartOffset, seek - video.FrameInterval), length, encoded, clip, false, cancellation))
                throw new InvalidDataException("所选区间没有可导出的视频帧。");
        }

        Run(ffmpeg, cancellation, "-hide_banner", "-loglevel", "error", "-nostdin", "-y",
            "-i", clip, "-map", "0:v:0", "-frames:v", "1", "-q:v", "2", "-threads", "1", "-update", "1", cover);
    }

    private bool EncodeClip(string source, VideoInfo video, decimal seek, decimal length, string encoded, string target,
        bool withAudio, CancellationToken cancellation)
    {
        decimal end = Math.Max(length, 1m / 30);
        string filter = "tpad=stop_mode=clone:stop_duration=0.1,fps=30:start_time=0," +
            "scale='min(1920,max(2,iw*sar))':'min(1920,max(2,ih))':force_original_aspect_ratio=decrease:" +
            "force_divisible_by=2:reset_sar=1:out_color_matrix=bt709";
        var audio = withAudio ? new[] { "-map", "0:a:0?", "-c:a", "pcm_s16le" } : new[] { "-an" };
        var arguments = new[] { "-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-ss", Seconds(seek),
            "-i", source, "-t", Seconds(end + 0.05m), "-map", "0:" + video.StreamIndex.ToString(Invariant),
            "-filter_threads", "2", "-vf", filter, "-c:v", "libx264", "-preset", "fast", "-crf", "18", "-pix_fmt", "yuv420p",
            "-map_metadata", "-1", "-map_chapters", "-1", "-profile:v", "main", "-bf", "0", "-g", "30",
            "-color_range", "tv", "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709" };
        Run(ffmpeg, cancellation, arguments.Concat(audio).Concat(new[] { encoded }).ToArray());
        string info = Run(ffprobe, cancellation, "-v", "error", "-select_streams", "v:0", "-show_entries",
            "stream=codec_name", "-of", "csv=p=0", encoded);
        if (info.Trim().Length == 0)
            return false;

        // Trim PCM at the segment boundary before encoding AAC. Copying AAC packets can extend the MP4 past the cut.
        string rate = AudioSampleRate.ToString(Invariant);
        string samples = Math.Floor(length * AudioSampleRate).ToString(Invariant);
        string audioFilter = "aresample=" + rate + ":first_pts=0,atrim=end_sample=" + samples;
        string muxed = Path.ChangeExtension(target, "unpacked.mp4");
        Run(ffmpeg, cancellation, "-hide_banner", "-loglevel", "error", "-nostdin", "-y",
            "-i", encoded, "-t", Seconds(end), "-map", "0:v:0", "-map", "0:a:0?", "-c:v", "copy",
            "-af", audioFilter, "-c:a", "aac", "-b:a", "128k", "-ac", "2", "-ar", rate,
            "-metadata:s:v:0", "handler_name=VideoHandle", "-metadata:s:a:0", "handler_name=SoundHandle",
            "-movie_timescale", "10000", "-video_track_timescale", "90000", "-brand", "mp42", muxed);
        MotionPhotoMp4.Repack(muxed, target, cancellation);
        File.Delete(muxed);
        return true;
    }

    private static long WriteMotionPhoto(string cover, string clip, string target, CancellationToken cancellation)
    {
        byte[] jpeg = File.ReadAllBytes(cover);
        if (jpeg.Length < 4 || jpeg[0] != 0xff || jpeg[1] != 0xd8 ||
            jpeg[jpeg.Length - 2] != 0xff || jpeg[jpeg.Length - 1] != 0xd9)
            throw new InvalidDataException("无法生成有效的 JPEG 封面。");

        using (var video = File.OpenRead(clip))
        using (var output = File.Create(target))
        {
            // Keep FFmpeg's JFIF APP0 segment first, when present.
            int insert = jpeg.Length >= 6 && jpeg[2] == 0xff && jpeg[3] == 0xe0
                ? 4 + (jpeg[4] << 8) + jpeg[5] : 2;
            output.Write(jpeg, 0, insert);
            WriteJpegSegment(output, 0xe1, BuildXmp(video.Length));
            WriteJpegSegment(output, 0xe4, XiaomiMotionPhoto);
            output.Write(jpeg, insert, jpeg.Length - insert);
            CopyVideo(video, output, cancellation);
            return video.Length;
        }
    }

    private static void WriteJpegSegment(Stream output, byte marker, byte[] data)
    {
        int length = data.Length + 2;
        output.Write(new byte[] { 0xff, marker, (byte)(length >> 8), (byte)length }, 0, 4);
        output.Write(data, 0, data.Length);
    }

    private static byte[] BuildXmp(long videoLength)
    {
        // Match the XMP packet used by the reference that was accepted by WeChat. Only the MP4 length varies.
        const string packet = "http://ns.adobe.com/xap/1.0/\0" +
            "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\" x:xmptk=\"Adobe XMP Core 5.1.0-jc003\">\n" +
            "  <rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">\n" +
            "    <rdf:Description rdf:about=\"\"\n" +
            "        xmlns:GCamera=\"http://ns.google.com/photos/1.0/camera/\"\n" +
            "        xmlns:Container=\"http://ns.google.com/photos/1.0/container/\"\n" +
            "        xmlns:Item=\"http://ns.google.com/photos/1.0/container/item/\"\n" +
            "      GCamera:MotionPhoto=\"1\"\n" +
            "      GCamera:MotionPhotoVersion=\"1\"\n" +
            "      GCamera:MotionPhotoPresentationTimestampUs=\"0\">\n" +
            "      <Container:Directory>\n" +
            "        <rdf:Seq>\n" +
            "          <rdf:li rdf:parseType=\"Resource\">\n" +
            "            <Container:Item\n" +
            "              Item:Mime=\"image/jpeg\"\n" +
            "              Item:Semantic=\"Primary\"/>\n" +
            "          </rdf:li>\n" +
            "          <rdf:li rdf:parseType=\"Resource\">\n" +
            "            <Container:Item\n" +
            "              Item:Mime=\"video/mp4\"\n" +
            "              Item:Semantic=\"MotionPhoto\"\n" +
            "              Item:Length=\"{0}\"\n" +
            "              Item:Padding=\"0\"/>\n" +
            "          </rdf:li>\n" +
            "        </rdf:Seq>\n" +
            "      </Container:Directory>\n" +
            "    </rdf:Description>\n" +
            "  </rdf:RDF>\n" +
            "</x:xmpmeta>\n";
        return Encoding.UTF8.GetBytes(string.Format(Invariant, packet, videoLength));
    }

    public static void ExtractVideo(MotionPhotoSegment segment, string target, CancellationToken cancellation)
    {
        using (var input = File.OpenRead(segment.FilePath))
        using (var output = File.Create(target))
        {
            input.Position = input.Length - segment.VideoLength;
            CopyVideo(input, output, cancellation);
        }
    }

    private static void CopyVideo(Stream input, Stream output, CancellationToken cancellation)
    {
        byte[] buffer = new byte[128 * 1024];
        int count;
        while ((count = input.Read(buffer, 0, buffer.Length)) != 0)
        {
            cancellation.ThrowIfCancellationRequested();
            output.Write(buffer, 0, count);
        }
    }

    private static string Commit(string staging, string root, string stem)
    {
        for (int n = 1; ; n++)
        {
            string suffix = n == 1 ? "" : "_" + n.ToString(Invariant);
            string path = Path.Combine(root, stem + "_MotionPhoto" + suffix);
            if (File.Exists(path) || Directory.Exists(path))
                continue;
            try
            {
                Directory.Move(staging, path);
                return path;
            }
            catch (IOException)
            {
                if (!File.Exists(path) && !Directory.Exists(path))
                    throw;
            }
        }
    }

    private static string Run(string executable, CancellationToken cancellation, params string[] args)
    {
        cancellation.ThrowIfCancellationRequested();
        var settings = new ProcessStartInfo(executable, string.Join(" ", args.Select(Quote)))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        using (Process process = Process.Start(settings))
        using (cancellation.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }))
        {
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            process.WaitForExit();
            string error = errors.GetAwaiter().GetResult().Trim();
            string result = output.GetAwaiter().GetResult();
            cancellation.ThrowIfCancellationRequested();
            if (process.ExitCode != 0)
                throw new InvalidOperationException(Path.GetFileNameWithoutExtension(executable) + " 处理失败。\n" + error);
            return result;
        }
    }

    private static string Quote(string argument)
    {
        return "\"" + System.Text.RegularExpressions.Regex.Replace(argument, "(\\\\*)(\"|$)",
            match => new string('\\', match.Groups[1].Length * 2) + (match.Groups[2].Value == "\"" ? "\\\"" : "")) + "\"";
    }

    private static string FindTool(string name)
    {
        var folders = new[] { AppDomain.CurrentDomain.BaseDirectory }.Concat(
            (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator));
        foreach (string item in folders)
        {
            string folder = item.Trim().Trim('"');
            if (folder.Length == 0)
                continue;
            string path = Path.Combine(folder, name);
            if (File.Exists(path))
                return Path.GetFullPath(path);
        }
        throw new FileNotFoundException("找不到 " + name + "。请将 FFmpeg 8 或更新版的 ffmpeg.exe 和 ffprobe.exe 放到应用所在文件夹，或加入 PATH。");
    }

    private static Dictionary<string, object> Map(Dictionary<string, object> map, string key)
    {
        return Get(map, key) as Dictionary<string, object>;
    }

    private static object Get(Dictionary<string, object> map, string key)
    {
        object value;
        return map != null && map.TryGetValue(key, out value) ? value : null;
    }

    private static decimal Number(object value)
    {
        decimal number;
        return decimal.TryParse(Convert.ToString(value, Invariant), NumberStyles.Float, Invariant, out number) ? number : 0;
    }

    private static string Seconds(decimal value)
    {
        return value.ToString("0.######", Invariant);
    }
}
