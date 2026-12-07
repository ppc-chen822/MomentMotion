import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { FFmpeg } from '@ffmpeg/ffmpeg';
import { toBlobURL } from '@ffmpeg/util';
import { countSegments, exportSegments, inspect, WECHAT_SECONDS, type Segment, type VideoInfo } from './lib/converter';
import './App.css';

type Mode = 'wechat' | 'custom';

const BASE = import.meta.env.BASE_URL;
const DESKTOP_URL = 'https://github.com/ppc-chen822/MomentMotion/releases/latest';
const NOTICE_KEY = 'momentmotion:web-notice-hidden';

/**
 * Rough in-browser encoding budget. Measured on a desktop browser: a 3 s 1080p
 * segment takes ~11 s, so a 1080p export runs at roughly 3.6x realtime, and the
 * cost scales close to linearly with pixel count. Single-threaded wasm, so this
 * is about as good as the estimate can get without profiling each file.
 */
function estimateExportSeconds(video: VideoInfo): number {
  const pixels = video.width * video.height;
  const scale = Math.max(0.6, pixels / (1920 * 1080));
  return video.duration * 3.6 * scale;
}

function formatRoughMinutes(seconds: number): string {
  if (seconds < 90) return '1–2 分钟';
  return `${Math.round(seconds / 60)} 分钟左右`;
}

function toBlobPart(bytes: Uint8Array): ArrayBuffer {
  return bytes.buffer.slice(bytes.byteOffset, bytes.byteOffset + bytes.byteLength) as ArrayBuffer;
}

function formatTime(seconds: number): string {
  const total = Math.floor(seconds);
  const h = Math.floor(total / 3600);
  const m = Math.floor((total % 3600) / 60);
  const s = total % 60;
  if (h > 0) return `${h}:${String(m).padStart(2, '0')}:${String(s).padStart(2, '0')}`;
  return `${m}:${String(s).padStart(2, '0')}`;
}

function downloadBlob(blob: Blob, name: string): void {
  const url = URL.createObjectURL(blob);
  const a = document.createElement('a');
  a.href = url;
  a.download = name;
  document.body.appendChild(a);
  a.click();
  a.remove();
  setTimeout(() => URL.revokeObjectURL(url), 1000);
}

function App() {
  const ffmpegRef = useRef<FFmpeg | null>(null);
  const [loadState, setLoadState] = useState<'idle' | 'loading' | 'ready' | 'error'>('idle');
  const [loadError, setLoadError] = useState('');
  const [loadProgress, setLoadProgress] = useState('');
  const [file, setFile] = useState<File | null>(null);
  const [video, setVideo] = useState<VideoInfo | null>(null);
  const [mode, setMode] = useState<Mode>('wechat');
  const [customSeconds, setCustomSeconds] = useState('3');
  const [dragging, setDragging] = useState(false);
  const [busy, setBusy] = useState(false);
  const [progress, setProgress] = useState({ done: 0, total: 0, label: '' });
  const [segments, setSegments] = useState<Segment[]>([]);
  const [selected, setSelected] = useState(0);
  const [message, setMessage] = useState('');
  const [showQr, setShowQr] = useState(false);
  const [noticeHidden, setNoticeHidden] = useState(() => {
    try {
      return localStorage.getItem(NOTICE_KEY) === '1';
    } catch {
      return false;
    }
  });
  const cancelRef = useRef(false);

  const seconds = mode === 'wechat' ? WECHAT_SECONDS : Number(customSeconds);
  const estimated = useMemo(
    () => (video && seconds > 0 ? countSegments(video.duration, seconds) : 0),
    [video, seconds],
  );
  // Anything past a minute of 1080p takes several minutes in the browser; past that point
  // the desktop build is simply the better tool, so say so instead of letting them wait.
  const slow = useMemo(() => {
    if (!video) return null;
    const pixels = video.width * video.height;
    const heavy = video.duration > 60 || pixels > 1920 * 1080;
    if (!heavy) return null;
    return formatRoughMinutes(estimateExportSeconds(video));
  }, [video]);

  const hideNotice = useCallback(() => {
    setNoticeHidden(true);
    try {
      localStorage.setItem(NOTICE_KEY, '1');
    } catch {
      /* private mode: the banner just returns next visit */
    }
  }, []);

  const createEngine = useCallback(async (): Promise<FFmpeg> => {
    const ffmpeg = new FFmpeg();
    ffmpeg.on('progress', ({ progress: p }) => {
      if (p > 0 && p < 1) setLoadProgress(`解码中 ${Math.round(p * 100)}%`);
    });
    const [coreURL, wasmURL] = await Promise.all([
      toBlobURL(`${BASE}ffmpeg/ffmpeg-core.js`, 'text/javascript'),
      toBlobURL(`${BASE}ffmpeg/ffmpeg-core.wasm`, 'application/wasm'),
    ]);
    await ffmpeg.load({ coreURL, wasmURL });
    return ffmpeg;
  }, []);

  const ensureLoaded = useCallback(async (): Promise<FFmpeg> => {
    if (ffmpegRef.current && loadState === 'ready') return ffmpegRef.current;
    setLoadState('loading');
    setLoadError('');
    try {
      setLoadProgress('加载编码引擎（约 31 MB）…');
      const ffmpeg = await createEngine();
      ffmpegRef.current = ffmpeg;
      setLoadState('ready');
      setLoadProgress('');
      return ffmpeg;
    } catch (e) {
      const msg = e instanceof Error ? e.message : String(e);
      setLoadError(msg);
      setLoadState('error');
      throw e;
    }
  }, [loadState, createEngine]);

  const openFile = useCallback(async (picked: File) => {
    setMessage('');
    setSegments([]);
    setVideo(null);
    setFile(picked);
    try {
      setLoadProgress('读取视频信息…');
      const info = await inspect(picked);
      setVideo(info);
      setLoadProgress('');
    } catch (e) {
      setMessage(e instanceof Error ? e.message : String(e));
      setLoadProgress('');
    }
  }, [ensureLoaded]);

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'o') {
        e.preventDefault();
        document.getElementById('file-input')?.click();
      }
      if (e.key === 'Escape') setShowQr(false);
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, []);

  /**
   * ffmpeg.wasm never releases heap between exec() calls, so a long export eventually hits
   * the 2 GB wasm ceiling. Swap in a fresh engine (source re-written) to reclaim it.
   */
  const reloadEngine = useCallback(async (picked: File): Promise<FFmpeg> => {
    try { ffmpegRef.current?.terminate(); } catch { /* already gone */ }
    ffmpegRef.current = null;
    const fresh = await createEngine();
    await fresh.writeFile('source', new Uint8Array(await picked.arrayBuffer()));
    ffmpegRef.current = fresh;
    return fresh;
  }, [createEngine]);

  const runExport = useCallback(async () => {
    if (!file || !video || busy) return;
    if (mode === 'custom' && (!Number.isFinite(seconds) || seconds < 0.1 || seconds > 3600)) {
      setMessage('请输入 0.1 至 3600 秒');
      return;
    }
    setBusy(true);
    setMessage('');
    setSegments([]);
    cancelRef.current = false;
    try {
      // Always start from a clean engine: ffmpeg.wasm never reclaims heap, so a second
      // export on the same instance begins with less headroom than the first.
      try { ffmpegRef.current?.terminate(); } catch { /* already gone */ }
      ffmpegRef.current = null;
      const ffmpeg = await ensureLoaded();
      setLoadProgress('载入视频到编码引擎…');
      await ffmpeg.writeFile('source', new Uint8Array(await file.arrayBuffer()));
      const result = await exportSegments(ffmpeg, 'source', video, seconds, {
        onProgress: (done, total, label) => { setLoadProgress(''); setProgress({ done, total, label }); },
        shouldCancel: () => cancelRef.current,
        reloadEngine: () => reloadEngine(file),
      });
      setSegments(result);
      setSelected(0);
      setMessage(`已生成 ${result.length} 张实况图，点文件名单独下载，或全部下载。`);
    } catch (e) {
      const msg = e instanceof Error ? e.message : String(e);
      setMessage(msg);
      // A trapped wasm module can no longer run ffmpeg, so drop it; the next export builds
      // a fresh one instead of failing instantly with "null function".
      if (/内存不足|out of bounds|Aborted/i.test(msg)) {
        try { ffmpegRef.current?.terminate(); } catch { /* already gone */ }
        ffmpegRef.current = null;
      }
    } finally {
      setBusy(false);
      setProgress({ done: 0, total: 0, label: '' });
    }
  }, [file, video, busy, mode, seconds, ensureLoaded, reloadEngine]);

  const selectedSegment = segments[selected];
  const validSeconds = mode === 'wechat' || (Number.isFinite(seconds) && seconds >= 0.1 && seconds <= 3600);

  return (
    <div className="app-shell">
      <div className="titlebar">
        <img src={`${BASE}brand/mark.png`} alt="" className="titlebar-mark" />
        <span>片刻实况</span>
        <span className="titlebar-sub">MomentMotion · 网页版</span>
      </div>

      <header className="header">
        <img src={`${BASE}brand/mark.png`} alt="" className="header-mark" />
        <div>
          <h1>视频转动态照片</h1>
          <p>先选导出方式，再导出：微信贴图固定每段 3 秒，自定义按填写时长切分</p>
        </div>
      </header>

      {!noticeHidden && (
        <div className="notice">
          <div className="notice-body">
            <strong>网页版在浏览器里编码，速度很慢，建议下载桌面版使用</strong>
            <span>
              这里全程靠单线程 wasm 运算：1 分钟 1080p 约需 3–4 分钟，4K 更慢，长视频还可能因内存不足中断。
              桌面版是原生程序，同样的视频几十秒就能完成，且不依赖浏览器。
            </span>
          </div>
          <a className="notice-cta" href={DESKTOP_URL} target="_blank" rel="noreferrer">
            下载桌面版
          </a>
          <button type="button" className="notice-close" aria-label="不再提示" onClick={hideNotice}>
            ×
          </button>
        </div>
      )}

      <div className="workspace">
        <section className="controls">
          <div
            className={`dropzone ${dragging ? 'dragging' : ''}`}
            onDragOver={(e) => { e.preventDefault(); setDragging(true); }}
            onDragLeave={() => setDragging(false)}
            onDrop={(e) => {
              e.preventDefault();
              setDragging(false);
              const f = e.dataTransfer.files?.[0];
              if (f) void openFile(f);
            }}
            onClick={() => document.getElementById('file-input')?.click()}
          >
            <input
              id="file-input"
              type="file"
              accept="video/*,.mp4,.mov,.mkv,.avi,.webm,.m4v,.wmv,.ts,.mts,.m2ts,.flv,.3gp"
              hidden
              onChange={(e) => {
                const f = e.target.files?.[0];
                if (f) void openFile(f);
                e.target.value = '';
              }}
            />
            <div className="drop-icon">＋</div>
            <div className="drop-title">{file ? file.name : '把视频拖到这里，或点击选择'}</div>
            <div className="drop-hint">
              {video ? `${video.width}×${video.height} · ${formatTime(video.duration)}` : '支持 mp4 / mov / mkv / avi / webm 等'}
            </div>
          </div>

          <div className="field-label">导出方式</div>
          <div className="mode-switch" role="radiogroup" aria-label="导出方式">
            <button
              type="button"
              className={mode === 'wechat' ? 'active' : ''}
              onClick={() => setMode('wechat')}
            >
              微信贴图
            </button>
            <button
              type="button"
              className={mode === 'custom' ? 'active' : ''}
              onClick={() => setMode('custom')}
            >
              自定义时长
            </button>
          </div>
          <div className="mode-hint">
            {mode === 'wechat'
              ? '每段锁定 3 秒，公众号「贴图」上传可保存发布'
              : '0.1–3600 秒，支持小数，末段不足时原样保留'}
          </div>

          <div className="field-row">
            <label htmlFor="seconds">每段秒数</label>
            <input
              id="seconds"
              type="number"
              min="0.1"
              max="3600"
              step="0.1"
              value={mode === 'wechat' ? '3' : customSeconds}
              disabled={mode === 'wechat'}
              onChange={(e) => setCustomSeconds(e.target.value)}
            />
            <span className="unit">秒</span>
          </div>
          <div className={`estimate ${validSeconds ? '' : 'invalid'}`}>
            {video
              ? validSeconds
                ? `预计导出 ${estimated} 张`
                : '请输入 0.1 至 3600 秒'
              : '选择视频后显示预计张数'}
          </div>
          {slow && (
            <div className="slow-hint">
              这个视频在网页版预计要 <b>{slow}</b>，期间不能关闭标签页。
              <a href={DESKTOP_URL} target="_blank" rel="noreferrer">改用桌面版</a>可大幅缩短。
            </div>
          )}

          <div className="action-row">
            <button
              type="button"
              className="primary"
              disabled={!file || !video || busy || !validSeconds || loadState === 'error'}
              onClick={() => void runExport()}
            >
              {mode === 'wechat' ? '导出微信贴图' : '导出动态照片'}
            </button>
            {busy && (
              <button type="button" className="ghost" onClick={() => { cancelRef.current = true; }}>
                取消
              </button>
            )}
          </div>
          {loadState === 'loading' && <div className="status-line">{loadProgress}</div>}
          {loadState === 'error' && <div className="status-line error">引擎加载失败：{loadError}</div>}
          {busy && <div className="status-line">{progress.label}（{progress.done}/{progress.total}）</div>}
          {message && <div className="status-line message">{message}</div>}
        </section>

        <section className="preview">
          <div className="preview-canvas">
            {selectedSegment ? (
              <img src={URL.createObjectURL(new Blob([toBlobPart(selectedSegment.jpeg)], { type: 'image/jpeg' }))} alt="选中片段封面" />
            ) : (
              <div className="preview-empty">
                <div className="preview-emoji">▦</div>
                <div>导出后可在此查看封面</div>
                <div className="preview-empty-hint">点下方文件名切换片段</div>
              </div>
            )}
          </div>
          <div className="segment-bar">
            {segments.length > 0 ? (
              <>
                <div className="timeline">
                  {segments.map((s, i) => (
                    <button
                      type="button"
                      key={s.name}
                      className={i === selected ? 'active' : ''}
                      style={{ flex: s.end - s.start }}
                      title={`${formatTime(s.start)} – ${formatTime(s.end)}`}
                      onClick={() => setSelected(i)}
                    />
                  ))}
                </div>
                <div className="segment-info">
                  <span>{selectedSegment ? `${formatTime(selectedSegment.start)} – ${formatTime(selectedSegment.end)}` : ''}</span>
                  <button
                    type="button"
                    onClick={() => {
                      if (selectedSegment) {
                        downloadBlob(new Blob([toBlobPart(selectedSegment.jpeg)], { type: 'image/jpeg' }), selectedSegment.name);
                      }
                    }}
                  >
                    下载当前
                  </button>
                  <button
                    type="button"
                    disabled={busy}
                    onClick={() => {
                      for (const s of segments) {
                        downloadBlob(new Blob([toBlobPart(s.jpeg)], { type: 'image/jpeg' }), s.name);
                      }
                    }}
                  >
                    全部下载
                  </button>
                </div>
              </>
            ) : (
              <div className="segment-placeholder">选择片段后可下载 · 全部下载会逐个保存到浏览器下载目录</div>
            )}
          </div>
        </section>
      </div>

      <footer className="footer">
        <span className="footer-note">全程在本机浏览器处理，不上传任何文件</span>
        <div className="footer-actions">
          <a className="footer-link" href={DESKTOP_URL} target="_blank" rel="noreferrer">
            下载桌面版（更快）
          </a>
          <button type="button" className="follow" onClick={() => setShowQr(true)}>
            <span className="qr-glyph">▦</span> 关注公众号
          </button>
        </div>
      </footer>

      {showQr && (
        <div className="qr-overlay" onClick={() => setShowQr(false)}>
          <div className="qr-dialog" onClick={(e) => e.stopPropagation()}>
            <h2>关注公众号 · 皮皮陈工作室</h2>
            <img src={`${BASE}brand/qr.jpg`} alt="公众号二维码" />
            <p>点击任意处或按 Esc 关闭</p>
          </div>
        </div>
      )}
    </div>
  );
}

export default App;
