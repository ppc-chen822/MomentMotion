<div align="center">

<img src="branding/momentmotion-logo.png?v=2" alt="片刻实况 MomentMotion" width="340">

**把一段视频按秒切分，每段封成一张安卓相册能长按播放的动态照片**

[![Platform](https://img.shields.io/badge/platform-Windows%2010%20%2F%2011%20x64-0078D4.svg)](#-从源码构建)
[![Runtime](https://img.shields.io/badge/.NET%20Framework-4.x-512BD4.svg)](#-从源码构建)
[![Format](https://img.shields.io/badge/format-Motion%20Photo-5953D9.svg)](#-输出长什么样)
[![Offline](https://img.shields.io/badge/offline-100%25-3C873A.svg)](#-已有功能)

</div>

---

拖进一段视频，按设定的秒数切成若干段，每段输出一张 `.jpg`。这张图表面是照片，尾部长着一小段 H.264 视频——安卓相册和微信公众号「贴图」会把它当**动态照片**：不点开是静图，长按或点开就动。

转换全程在本机完成：不联网、不上传、不需要账号。

> 输出是 **Android / Google Motion Photo 标准**，走小米、OPPO、vivo 那套相册识别逻辑。它不是苹果的 Live Photo，iPhone 上不会长按播放。

## 🧩 已有功能

**导入**

- 拖拽到窗口、点「选择视频」、按 `Ctrl+O`，三种入口
- 支持 mp4 / mov / mkv / avi / webm / m4v / wmv / ts / mts / m2ts / flv / 3gp

**导出方式**

- 顶部显式二选一，不存在「该点哪个按钮」的歧义：
  - **微信贴图** —— 每段锁定 3 秒，秒数框自动变灰，按钮变「导出微信贴图」
  - **自定义时长** —— 0.1–3600 秒，支持小数，按钮为「导出动态照片」
- 只有一个导出按钮，文案跟着模式走
- 末段不足设定时长时原样保留，不补帧、不拉伸
- 导出前给出「预计导出 N 张」，改秒数实时更新
- 随时可取消（「取消」按钮）；导出中关窗口会先取消再退出

**结果查看**

- 分段时间轴：按分段比例画刻度，标出总时长与选中片段的时间区间
- 选中片段后可预览封面、`播放片段`（调系统播放器看这段原片）、`打开目录`（跳到导出文件夹）
- 输出目录默认在源视频所在文件夹，也可点「更改目录」另选；重名自动加 `_2`、`_3`

**运行时**

- 不重编码画质雪崩：H.264 CRF 18、最长边 1920、30 fps；有音轨则按 AAC 128k 保留原声
- 落盘是原子的：所有段先在临时目录生成，全部成功才整体移入目标目录，取消或崩溃不留半成品
- 界面字体（阿里巴巴普惠体 3.0）以资源内嵌在 exe 里，换台电脑不会退化成宋体
- 安装版内置 FFmpeg 与 ffprobe，装完即用、无需配环境

## 👀 输出长什么样

```
D:\Videos\
├─ 旅行.mp4                                  ← 源视频
└─ 旅行_MotionPhoto\                          ← 每次导出新建，重名自动加 _2、_3
   ├─ MVIMG_20261206_203412_0001_MP.jpg       ← 第 1 段（0–3s）
   ├─ MVIMG_20261206_203412_0002_MP.jpg       ← 第 2 段（3–6s）
   └─ MVIMG_20261206_203412_0003_MP.jpg       ← 末段不足 3 秒，原样保留
```

每张 `_MP.jpg` 就是「一整张 JPEG」后面直接接「一整段 MP4」，中间没有任何额外包装。告诉读取方「尾巴上有视频」的线索藏在 JPEG 头部的 XMP 里：

| 顺序 | 内容 | 说明 |
|---|---|---|
| 1 | JPEG 头部 | `SOI` → `APP0`(JFIF) → `APP1`(XMP：`Item:Length` = 视频字节数) → `APP4`(小米标识) |
| 2 | JPEG 图像数据 | 该段首帧的压缩数据，以 `EOI` 结束 |
| 3 | 内嵌 MP4 | 该段完整视频（`moov` + `mdat`），字节数**逐字节等于** XMP 里的 `Item:Length` |

看图软件读前两段，看到普通照片就停了；相册和微信读到 XMP 后，按 `Item:Length` 从文件末尾倒取这么多字节，拿到 MP4 再播放。所以偏移算错一个字节，整张就废——封装层只做字节拼接，不做二次转码。

XMP 用 Google 那套命名空间（`GCamera:MotionPhoto` + `Container:Directory` + `Item:Length`），不是小米早期的 `MicroVideo` 旧标准；这一点是拿小米 14 相机直出的文件逐字节比对之后定的。

## 📖 使用流程

1. **导入视频** —— 拖进窗口，或「选择视频」，或 `Ctrl+O`。
2. **选导出方式** —— 「微信贴图」或「自定义时长」，下方提示行会说明当前选择意味着什么。
3. **填秒数**（仅自定义方式）—— 0.1 至 3600，支持小数；时间轴同步显示分段。
4. **点导出** —— 看到进度与逐段状态，可随时取消。
5. **传手机** —— 用数据线或 QQ 传**原始文件**，不要用微信「文件传输助手」（会二次压缩，压缩完就是普通 JPG 了）。

例：7.4 秒的视频按每段 3 秒切，得到 3.0 s、3.0 s、1.4 s 三张。

## ⏱ 微信「贴图」：3 秒是硬门槛

微信的校验分两个阶段，**能上传 ≠ 能保存**：

| 阶段 | 检查什么 | 4 秒文件 |
|---|---|---|
| 上传 | 是否 JPEG、能否识别内嵌媒体、体积是否超限 | **通过** |
| 保存 / 发布 | 完整解析：读 XMP 取偏移、拆 MP4、校验轨道与**时长** | **失败**，报「实况图异常」 |

同封面、同容器、同源码，只把视频截到 3 秒，结果就翻转：

- **3.000 秒 → 上传、保存、发布全通过**（小米 14 + 公众号后台实测）
- **4.000 秒 → 保存时报「实况图异常」**
- 3.0–4.0 之间的精确边界未测

其余曾被怀疑的因素实测**都不参与判定**：封面无 Exif / 无 ICC、段序与原生不同、带 `Lavc` 版本签名、容器里有 `sgpd`/`sbgp`、体积 2.59 MB 或 0.89 MB——微信照收。所以「微信贴图」只做一件事：把每段锁在 3 秒，其余参数与通用导出完全一致。

（以上来自单变量对照实验，可用 `tools/build_native_like.py` 复现，见「复现结论」。）

## 🚀 从源码构建

需要 Windows 10/11 自带的 .NET Framework 4.x 编译器，不装 SDK、不用 NuGet：

```powershell
# 编译出 MotionPhoto.exe（约 30 MB）
.\build.ps1

# 或指定输出路径
.\build.ps1 -OutputPath .\dist\MotionPhoto.exe
```

运行需同目录放好 `ffmpeg.exe`、`ffprobe.exe`，或让它们在 `PATH` 里。

## 📦 打包离线安装包

安装包约 150 MB（内含 FFmpeg 与 ffprobe），体积原因不进仓库，需要时自己打：

```powershell
python packaging\build_msi.py <FFmpeg发行包目录>
```

该目录需内含 `bin`、`LICENSE`、`README.txt`，且这份 FFmpeg 构建要支持 `libx264`。产出 `MotionPhoto-Setup-x64.msi`：双击安装、开始菜单启动、卸载走「设置 → 应用」。许可证、供应方说明与编译配置会一并打入。

## 📁 目录结构

```
MomentMotion/
├── MotionPhotoApp.cs           # 窗口与全部界面（WinForms 自绘，无第三方 UI 库）
├── MotionPhotoConverter.cs     # 主流程：探测 → 编码 → 切段 → 封装 → 原子落盘
├── MotionPhotoMp4.cs           # MP4 封装与 box 写入（moov/mdat、轨道时间表）
├── InterfaceFonts.cs           # 内嵌字体的加载与 GDI 注册
├── build.ps1                   # 用系统自带编译器构建，无需 SDK
├── fonts/                      # 阿里巴巴普惠体 3.0（编译时嵌入 exe）
├── branding/                   # momentmotion-logo.png / momentmotion-icon.png / momentmotion.ico
├── packaging/build_msi.py      # 调 Windows Installer API + MakeCab 生成离线 MSI
├── tools/build_native_like.py  # 单变量对照样本生成器
├── README.md
└── .gitignore
```

仓库只放源码与构建脚本；`MotionPhoto.exe`、`*.msi`、`variants/` 都在 `.gitignore` 里。

## 📋 参数速查

| 项目 | 值 |
|---|---|
| 视频编码 | H.264（`libx264`），Main Profile，`yuv420p`，无 B 帧 |
| 画质 / 帧率 | CRF 18，`-preset fast`；固定 30 fps |
| 分辨率 | 最长边 ≤ 1920，等比缩放，宽高取偶数 |
| 色彩 | `bt709`（range / primaries / trc 全标注） |
| 音频 | AAC-LC，128 kbps，44.1 kHz 立体声（源无音轨则不加） |
| 容器 | MP4，`brand mp42`，`movie_timescale 10000`，`video_track_timescale 90000` |
| 切段 | 先编中间件，再 `-c:v copy` 切段，音轨按样本边界对齐 |
| 封面 | 该段首帧，JPEG `-q:v 2` |
| 命名 / 目录 | `MVIMG_yyyyMMdd_HHmmss_0001_MP.jpg`；`<源文件名>_MotionPhoto` |
| 时长 | 自定义 0.1–3600 秒；微信贴图固定 3.000 秒 |
| 运行环境 | Windows 10 / 11，64 位，.NET Framework 4.x（系统自带） |

## 🔁 复现结论

`tools/build_native_like.py` 以手机原生实况图为头段模板，批量生成「只差一个变量」的样本，用来复核上面那条 3 秒结论：

| 样本 | 变量 | 结果 |
|---|---|---|
| `X1_native_control` | 原生文件原样 | ✅ 通过 → 测试方法有效 |
| `X2_3s_nativehead` | 3.000s + 原生头段 | ✅ 通过 |
| `X3_3s_apphead` | 3.000s + 本工具头段 | ✅ 通过 → 头段差异无关 |
| `X4_4s_nativehead` | 4.000s + 原生头段 | ❌ 报「实况图异常」 |
| `X5_3s_lowbitrate` | 3.000s + 0.89 MB | ✅ 通过 → 体积无关 |

结论从表里读：**只有时长是门槛**。改封装逻辑前后各跑一遍，避免被「看起来像问题」的细节带偏。

## ❓ FAQ

**微信贴图为什么只能 3 秒？**
实测 3.000 秒能保存发布，4.000 秒必报异常。这是试出来的，不是文档规定的。自定义时长不受此限。

**文件明明能播，微信却说「实况图异常」？**
播放器和校验器是两套逻辑：相册、ffmpeg 是宽容型解析器，能解就放；微信在保存阶段做严格校验，超限直接拒绝。

**iPhone 能用吗？**
不能。输出是 Android / Google Motion Photo，iOS 的 Live Photo 是另一套结构（依赖 Apple 私有 maker note 与配对视频）。

**会掉画质吗？**
会重编码一次（CRF 18 / 最长边 1920 / 30 fps），接近视觉无损但不是原片比特流。要求绝对原画质的话不合适。

**传到手机后不动了？**
多半是被二次压缩。别用微信「文件传输助手」发图片，改用数据线或 QQ，传完核对文件体积是否与电脑一致。

**能批量处理多个视频吗？**
不能，一次一段。

## 📄 License

本仓库暂未附带 LICENSE 文件，默认保留所有权利。对外分发时另有两处授权需留意：

- **FFmpeg** —— 安装包内是外部构建，遵循其 LGPL/GPL 条款，需随包附许可证文本（`build_msi.py` 已打入）。
- **阿里巴巴普惠体 3.0** —— 免费商用，但**再分发**需遵守其授权条款；本项目把 ttf 内嵌进 exe，公开前请确认。

## 🙏 致谢

FFmpeg（探测 / 编码 / 切段 / 封装）、阿里巴巴普惠体 3.0（界面字体）、Google Motion Photo 规范（XMP 声明与容器语义）、小米 14 相机直出的实况照片（字节级参照模板）。

---

<div align="center">

<sub>转换全在本机完成 · 素材不外传 · 没有账号也没有遥测</sub>

</div>
