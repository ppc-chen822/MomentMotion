# 片刻实况 · 网页版

浏览器本地运行的 Motion Photo 生成器。视频不上传，全部在浏览器内用 FFmpeg.wasm 编码、封装，输出与桌面版结构一致的动态照片。

## 在线使用

<https://ppc-chen822.github.io/MomentMotion/>

需要新版 Chrome / Edge。首次打开会加载约 31 MB 的编码引擎，之后浏览器缓存。手机浏览器支持不完整，建议用电脑。

## 开发

```bash
cd web
npm install
npm run dev          # 本地开发
npm run build        # 生产构建，输出到 dist/
npm run preview      # 预览构建产物
```

## 架构

```
src/
├─ App.tsx              界面（Vite + React + TS，复刻桌面版布局）
├─ lib/
│  ├─ converter.ts      编码流程：inspect / exportSegments
│  ├─ mp4.ts            MP4 box 重构（MotionPhotoMp4.cs 的逐行移植）
│  └─ motionPhoto.ts    JPEG + XMP + MP4 拼接（WriteMotionPhoto / BuildXmp 的移植）
public/
├─ ffmpeg/              FFmpeg.wasm core（31 MB，本地化，不依赖 CDN）
└─ brand/               图标与公众号二维码
```

编码链与桌面版 `MotionPhotoConverter.cs` 一致：`libx264 + pcm_s16le` 中间文件 → `-c:v copy` + AAC 封装 → 重排 MP4 box → 拼 XMP + 小米 APP4 段。

**唯一与桌面版的差异**：`scale` 滤镜的 `reset_sar=1` 在 FFmpeg.wasm 的旧版 FFmpeg 里不存在，改用等价的 `setsar=1` 后置滤镜。其余参数逐字对应。

## 验证

浏览器环境的验证脚本（需要 Playwright + 系统 Chrome）：

```bash
node scripts/e2e-browser.mjs        # 端到端：生成测试视频 → 导出 2 段 → 落盘到 .verify/out/
node scripts/verify-structure.mjs .verify/out/e2e-1_MP.jpg   # 校验字节结构
```

`e2e-browser.mjs` 在浏览器里用 lavfi 生成测试源，跑完整链路，把产物写到 `.verify/out/`。`verify-structure.mjs` 检查 JPEG 段序、XMP `Item:Length` 与 MP4 实际长度是否一致、MP4 box 树、`co64` 与 `meta` 是否存在。

端到端验证已通过：两段输出分别为 3.000s 与 2.000s，h264 1280×720 30fps + aac，box 结构与桌面版一致。微信上传实测需在手机上手动完成。

## 部署

GitHub Pages 部署 `web/dist`。已配置 `BASE_URL` 相对路径，子路径部署无需改代码。

```bash
npm run build
# 将 dist/ 推送到 gh-pages 分支，或在仓库 Settings → Pages 里选 GitHub Actions
```

## 限制

- 单线程编码，3 秒 1080p 约 10–30 秒，长视频更慢
- 分辨率超过 4096、时长超过 3600 秒的视频会被拒绝
- FFmpeg.wasm 是 GPL 构建，`public/ffmpeg/` 随包分发需遵守 GPLv3（参见桌面版 Release 内的 `FFmpeg-LICENSE.txt`）
