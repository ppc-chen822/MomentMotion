// Browser-side converter, ported from MotionPhotoConverter.cs.
// FFmpeg runs inside ffmpeg.wasm; there is no ffprobe in the wasm core, so Inspect()
// parses `ffmpeg -i` stderr instead. The encode chain matches the desktop app exactly.

import type { FFmpeg } from '@ffmpeg/ffmpeg';
import { repackMp4 } from './mp4';
import { writeMotionPhoto } from './motionPhoto';

export interface VideoInfo {
  duration: number;
  width: number;
  height: number;
  streamIndex: number; // 1-based like ffmpeg -map 0:N
  frameInterval: number;
  startOffset: number;
}

export interface Segment {
  index: number;
  start: number;
  end: number;
  name: string;
  jpeg: Uint8Array;
  videoLength: number;
}

export const WECHAT_SECONDS = 3;
const AUDIO_SAMPLE_RATE = 44100;
const MAX_DURATION = 3600;
const MAX_DIMENSION = 1920;

function assertOk(code: number, what: string): void {
  if (code !== 0) throw new Error(`${what} 失败（ffmpeg 退出码 ${code}）`);
}

/**
 * Remove a file from the emscripten filesystem. Whatever stays there lives for the whole
 * session, so a long export would pile up every clip / intermediate / muxed copy it ever
 * produced. Failures are ignored — cleanup must never break an export.
 */
async function removeQuiet(ffmpeg: FFmpeg, name: string): Promise<void> {
  try {
    await ffmpeg.deleteFile(name);
  } catch {
    /* not present */
  }
}

/**
 * Inspect a video via a native <video> element. This is more reliable than parsing
 * ffmpeg.wasm's stderr (whose log events are not emitted for `-i`-only commands).
 * The desktop app's ffprobe fields map as follows:
 *   duration/width/height -> video.duration / videoWidth / videoHeight
 *   streamIndex           -> 0 (the decoder always maps the first video stream)
 *   frameInterval         -> 1/30 (EncodeClip forces fps=30 anyway)
 *   startOffset           -> 0 (we always seek from the container start)
 */
export async function inspect(file: File): Promise<VideoInfo> {
  const url = URL.createObjectURL(file);
  try {
    const video = document.createElement('video');
    video.preload = 'metadata';
    video.muted = true;
    video.src = url;
    await new Promise<void>((resolve, reject) => {
      const timeout = setTimeout(() => reject(new Error('读取视频信息超时')), 15000);
      video.onloadedmetadata = () => { clearTimeout(timeout); resolve(); };
      video.onerror = () => { clearTimeout(timeout); reject(new Error('无法解码此视频文件')); };
    });
    const duration = video.duration;
    const width = video.videoWidth;
    const height = video.videoHeight;
    if (!Number.isFinite(duration) || duration <= 0) throw new Error('无法确定视频时长。');
    if (duration > MAX_DURATION) throw new Error('视频超过 3600 秒，网页版不支持。');
    if (!width || !height) throw new Error('未找到可用的视频轨道。');
    if (Math.max(width, height) > 4096) throw new Error('视频分辨率超过 4096，网页版不支持。');
    return {
      duration,
      width,
      height,
      streamIndex: 0,
      frameInterval: 1 / 30,
      startOffset: 0,
    };
  } finally {
    URL.revokeObjectURL(url);
  }
}

export function countSegments(duration: number, seconds: number): number {
  if (!(duration > 0) || !(seconds > 0)) throw new Error('时长参数无效');
  return Math.ceil(duration / seconds);
}

function seconds(value: number): string {
  return Number(value.toFixed(6)).toString();
}

/** Encode one segment: intermediate (libx264 + pcm_s16le) -> muxed MP4 -> repacked motion MP4. */
async function encodeSegment(
  ffmpeg: FFmpeg,
  source: string,
  video: VideoInfo,
  start: number,
  length: number,
  withAudio: boolean,
  token: { cancelled: boolean },
): Promise<Uint8Array | null> {
  const seek = start + video.startOffset;
  const end = Math.max(length, 1 / 30);
  // ffmpeg.wasm's older FFmpeg lacks the scale "reset_sar" option; use setsar=1 as a
  // post-filter instead. Everything else matches MotionPhotoConverter.cs exactly.
  const filter =
    'tpad=stop_mode=clone:stop_duration=0.1,fps=30:start_time=0,' +
    `scale='min(${MAX_DIMENSION},max(2,iw*sar))':'min(${MAX_DIMENSION},max(2,ih))':` +
    'force_original_aspect_ratio=decrease:force_divisible_by=2:out_color_matrix=bt709,setsar=1';
  const audioArgs = withAudio ? ['-map', '0:a:0?', '-c:a', 'pcm_s16le'] : ['-an'];

  const encodeArgs = [
    '-hide_banner', '-loglevel', 'error', '-nostdin', '-y',
    '-ss', seconds(seek), '-i', source, '-t', seconds(end + 0.05),
    '-map', `0:${video.streamIndex}`,
    '-filter_threads', '2', '-vf', filter,
    '-c:v', 'libx264', '-preset', 'fast', '-crf', '18', '-pix_fmt', 'yuv420p',
    '-map_metadata', '-1', '-map_chapters', '-1', '-profile:v', 'main', '-bf', '0', '-g', '30',
    '-color_range', 'tv', '-colorspace', 'bt709', '-color_primaries', 'bt709', '-color_trc', 'bt709',
    ...audioArgs, 'encoded.mov',
  ];
  let code = await ffmpeg.exec(encodeArgs);
  if (token.cancelled) return null;
  assertOk(code, '中间编码');

  // Detect empty range: if the intermediate has no video stream, retry one frame earlier.
  // `ffmpeg -i` with no output prints the stream banner at info level.
  let probe = '';
  const probeHandler = ({ message }: { message: string }) => { probe += message + '\n'; };
  ffmpeg.on('log', probeHandler);
  await ffmpeg.exec(['-hide_banner', '-loglevel', 'info', '-i', 'encoded.mov', '-f', 'null', '-']);
  ffmpeg.off('log', probeHandler);
  if (!/Video:\s*h264/i.test(probe)) return null;

  // Trim PCM at the segment boundary before AAC (copying AAC packets can extend the MP4).
  const samples = Math.floor(length * AUDIO_SAMPLE_RATE);
  const audioFilter = `aresample=${AUDIO_SAMPLE_RATE}:first_pts=0,atrim=end_sample=${samples}`;
  const muxArgs = [
    '-hide_banner', '-loglevel', 'error', '-nostdin', '-y',
    '-i', 'encoded.mov', '-t', seconds(end), '-map', '0:v:0', '-map', '0:a:0?', '-c:v', 'copy',
    '-af', audioFilter, '-c:a', 'aac', '-b:a', '128k', '-ac', '2', '-ar', String(AUDIO_SAMPLE_RATE),
    '-metadata:s:v:0', 'handler_name=VideoHandle', '-metadata:s:a:0', 'handler_name=SoundHandle',
    '-movie_timescale', '10000', '-video_track_timescale', '90000', '-brand', 'mp42', 'unpacked.mp4',
  ];
  code = await ffmpeg.exec(muxArgs);
  if (token.cancelled) return null;
  assertOk(code, 'MP4 封装');

  const muxed = await ffmpeg.readFile('unpacked.mp4');
  const repacked = repackMp4(muxed as Uint8Array);
  await removeQuiet(ffmpeg, 'encoded.mov');
  await removeQuiet(ffmpeg, 'unpacked.mp4');
  if (token.cancelled) return null;
  return repacked;
}

export interface ExportCallbacks {
  onProgress?: (done: number, total: number, label: string) => void;
  shouldCancel?: () => boolean;
  /**
   * Replace the wasm engine with a fresh instance (source file already written) so the
   * leaked heap is released. ffmpeg.wasm never returns memory to the module once exec()
   * has run, so a long export has to start over before it hits the 2 GB wasm ceiling.
   */
  reloadEngine?: () => Promise<FFmpeg>;
}

/** Segments per wasm engine before recycling it. See reloadEngine above. */
const SEGMENTS_PER_ENGINE = 4;

function memoryError(index: number, cause: unknown): Error {
  const detail = cause instanceof Error ? cause.message : String(cause);
  return new Error(
    `导出在第 ${index + 1} 段中断：浏览器可用内存不足（${detail}）。` +
      '请把视频剪短或降低分辨率后重试。',
  );
}

/** Export a source file into one Motion Photo per segment, in memory. */
export async function exportSegments(
  ffmpeg: FFmpeg,
  sourceName: string,
  video: VideoInfo,
  seconds: number,
  callbacks: ExportCallbacks = {},
): Promise<Segment[]> {
  const count = countSegments(video.duration, seconds);
  const segments: Segment[] = [];
  const token = { cancelled: false };
  const prefix = 'MVIMG_' + new Date().toISOString().replace(/[-:T]/g, '').slice(0, 13) + '_';
  let engine = ffmpeg;

  for (let index = 0; index < count; index++) {
    if (callbacks.shouldCancel?.()) { token.cancelled = true; break; }
    if (index > 0 && index % SEGMENTS_PER_ENGINE === 0 && callbacks.reloadEngine) {
      callbacks.onProgress?.(index, count, '重建编码引擎，释放内存');
      engine = await callbacks.reloadEngine();
    }
    const start = index * seconds;
    const end = Math.min(start + seconds, video.duration);
    callbacks.onProgress?.(index, count, `编码第 ${index + 1}/${count} 段`);

    try {
      let clip = await encodeSegment(engine, sourceName, video, start, end - start, true, token);
      if (!clip && start > 0) {
        clip = await encodeSegment(engine, sourceName, video, Math.max(video.startOffset, start - video.frameInterval), end - start, false, token);
      }
      if (!clip) throw new Error('所选区间没有可导出的视频帧。');
      // Keep an independent copy: writeFile() transfers the view into wasm memory.
      const clipForPackage = new Uint8Array(clip);

      callbacks.onProgress?.(index, count, `生成第 ${index + 1}/${count} 张封面`);
      await engine.writeFile('clip.mp4', clip);
      const code = await engine.exec([
        '-hide_banner', '-loglevel', 'error', '-nostdin', '-y',
        // '-huffman default' is required: this wasm build aborts (memory access out of
        // bounds) when the MJPEG encoder takes the optimised-Huffman-table path.
        '-i', 'clip.mp4', '-map', '0:v:0', '-frames:v', '1', '-huffman', 'default', '-q:v', '2', '-threads', '1', '-update', '1', 'cover.jpg',
      ]);
      assertOk(code, '封面生成');

      // ffmpeg.wasm reuses/reallocates its linear memory across exec() calls; readFile()
      // returns a view into that memory, so copy it out before the next operation.
      const coverView = await engine.readFile('cover.jpg');
      const cover = new Uint8Array(coverView as Uint8Array);
      await removeQuiet(engine, 'clip.mp4');
      await removeQuiet(engine, 'cover.jpg');
      const combined = writeMotionPhoto(cover, clipForPackage);
      const name = `${prefix}${String(index + 1).padStart(4, '0')}_MP.jpg`;
      segments.push({
        index, start, end, name,
        jpeg: combined.bytes,
        videoLength: combined.videoLength,
      });
      callbacks.onProgress?.(index + 1, count, `完成第 ${index + 1}/${count} 段`);
    } catch (e) {
      // A wasm trap (out-of-bounds / Aborted) leaves the engine unusable, so the raw
      // message ("RuntimeError: memory access out of bounds") is useless to the user.
      const message = e instanceof Error ? e.message : String(e);
      if (/out of bounds|Aborted|Cannot enlarge|OOM|memory/i.test(message)) {
        throw memoryError(index, e);
      }
      throw e;
    }
  }
  await removeQuiet(engine, sourceName);
  return segments;
}
