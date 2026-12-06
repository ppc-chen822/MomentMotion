using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: AssemblyTitle("片刻实况 MomentMotion")]
[assembly: AssemblyDescription("把视频按秒切分，封装成安卓相册可播放的动态照片（Motion Photo）")]
[assembly: AssemblyProduct("片刻实况 MomentMotion")]
[assembly: AssemblyCompany("皮皮陈工作室")]
[assembly: AssemblyCopyright("Copyright © 2026 皮皮陈工作室")]
[assembly: AssemblyVersion("1.0.1.0")]
[assembly: AssemblyFileVersion("1.0.1.0")]

internal static class Program
{
    [DllImport("user32.dll")]
    private static extern bool SetProcessDPIAware();

    [STAThread]
    private static void Main()
    {
        SetProcessDPIAware();
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new MotionPhotoWindow());
    }
}

internal sealed class MotionPhotoWindow : Form
{
    private static readonly Color Paper = Color.FromArgb(244, 243, 248);
    private static readonly Color Ink = Color.FromArgb(27, 29, 47);
    private static readonly Color Muted = Color.FromArgb(86, 91, 115);
    private static readonly Color Line = Color.FromArgb(223, 218, 236);
    private static readonly Color Accent = Color.FromArgb(89, 59, 209);
    private static readonly Color AccentDeep = Color.FromArgb(60, 35, 158);
    private static readonly Color Tint = Color.FromArgb(235, 228, 251);
    private static readonly Color Canvas = Color.FromArgb(27, 24, 41);
    private static readonly Color DisabledInk = Color.FromArgb(91, 82, 116);
    private static readonly Color Chrome = Color.FromArgb(250, 249, 252);
    private static readonly Color White = Color.White;

    private readonly ToolTip paths = new ToolTip();
    private readonly Label sourceName = TextLabel("把视频拖到这里", 10, Ink, true);
    private readonly Label sourceDetails = TextLabel("MP4、MOV、MKV 等", 9, Muted);
    private readonly Label outputName = TextLabel("默认保存到视频所在文件夹", 9, Muted);
    private readonly Label estimate = TextLabel("保留最后一段不足设定时长的内容", 9, Muted);
    private readonly Label modeHint = TextLabel("", 8.5f, Muted);
    private readonly Label secondUnit = TextLabel("秒", 9, Muted);
    private readonly Label status = TextLabel("等待导入视频", 9, Muted);
    private readonly Label timelineEnd = TextLabel("暂无片段", 9, Muted);
    private readonly Label previewCount = TextLabel("", 9, Muted);
    private readonly TextBox seconds = new TextBox { Text = "3", BorderStyle = BorderStyle.None };
    private readonly ProgressView progress = new ProgressView();
    private readonly ComboBox results = new ComboBox();
    private readonly SurfacePanel resultPlaceholder = new SurfacePanel(Color.FromArgb(246, 244, 249), 7, true);
    private readonly CoverView cover = new CoverView();
    private readonly SegmentTrack timeline = new SegmentTrack();
    private readonly SurfacePanel dropZone = new SurfacePanel(Color.FromArgb(249, 246, 255), 8, true) { Dashed = true };
    private readonly ActionButton browse = new ActionButton("选择视频", "upload");
    private readonly ActionButton chooseFolder = new ActionButton("更改目录", "folder");
    private readonly ActionButton export = new ActionButton("导出动态照片", "export", true);
    private readonly ModeSwitch modeSwitch = new ModeSwitch("微信贴图", "自定义时长");
    private readonly ActionButton cancel = new ActionButton("取消");
    private readonly ActionButton play = new ActionButton("播放片段", "play");
    private readonly ActionButton openFolder = new ActionButton("打开目录", "folder");
    private readonly QrCard qrCard = new QrCard();

    private MotionPhotoConverter converter;
    private VideoInfo video;
    private string sourcePath;
    private string outputPath;
    private string previewDirectory;
    private CancellationTokenSource operation;
    private bool closeWhenIdle;
    private string customSeconds = "3";

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    public MotionPhotoWindow()
    {
        Text = "片刻实况";
        ShowIcon = false;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }
        FormBorderStyle = FormBorderStyle.None;
        BackColor = Paper;
        ForeColor = Ink;
        Font = InterfaceFonts.Create(10);
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(1100, 738);
        MinimumSize = new Size(850, 686);
        Padding = new Padding(4);
        StartPosition = FormStartPosition.CenterScreen;
        AllowDrop = true;
        KeyPreview = true;

        var shell = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty };
        shell.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        shell.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3,
            Margin = Padding.Empty, Padding = new Padding(24, 0, 24, 0) };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 94));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        layout.Controls.Add(BuildHeader(), 0, 0);
        layout.Controls.Add(BuildWorkspace(), 0, 1);
        layout.Controls.Add(BuildStatus(), 0, 2);
        shell.Controls.Add(BuildTitleBar(), 0, 0);
        shell.Controls.Add(layout, 0, 1);
        Controls.Add(shell);

        modeSwitch.SelectedIndex = 1;
        browse.Click += async (sender, args) => await Browse();
        chooseFolder.Click += (sender, args) => PickFolder();
        export.Click += async (sender, args) => await Export();
        modeSwitch.SelectionChanged += (sender, args) => ApplyMode();
        cancel.Click += (sender, args) => Cancel();
        play.Click += async (sender, args) => await Play();
        openFolder.Click += (sender, args) => OpenResults();
        seconds.TextChanged += (sender, args) => UpdateEstimate();
        results.SelectedIndexChanged += (sender, args) => ShowSelection();
        KeyDown += async (sender, args) =>
        {
            if (args.Control && args.KeyCode == Keys.O && operation == null)
            {
                args.SuppressKeyPress = true;
                await Browse();
            }
        };
        BindDropTarget(this);
        BindDropTarget(dropZone);
        ApplyMode();
        FormClosing += (sender, args) =>
        {
            if (operation != null)
            {
                args.Cancel = true;
                closeWhenIdle = true;
                Cancel();
            }
        };
        FormClosed += (sender, args) =>
        {
            cover.SetPhoto(null);
            paths.Dispose();
            if (previewDirectory == null) return;
            try { Directory.Delete(previewDirectory, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        };
        UpdateControls();
    }

    private Control BuildTitleBar()
    {
        var bar = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = Chrome };
        bar.Paint += (sender, args) =>
        {
            DrawMark(args.Graphics, new Rectangle(9, (bar.Height - 16) / 2, 16, 16), Accent);
            using (var pen = new Pen(Line))
                args.Graphics.DrawLine(pen, 0, bar.Height - 1, bar.Width, bar.Height - 1);
        };
        var caption = TextLabel("片刻实况", 9, Ink, true);
        Place(bar, caption, 31, 0, 90, 25);
        MouseEventHandler move = (sender, args) =>
        {
            if (args.Button != MouseButtons.Left) return;
            if (args.Clicks == 2) { ToggleMaximize(); return; }
            ReleaseCapture();
            SendMessage(Handle, 0xA1, new IntPtr(2), IntPtr.Zero);
        };
        bar.MouseDown += move;
        caption.MouseDown += move;
        AddCaptionButton(bar, "关闭", 42, Close);
        AddCaptionButton(bar, "最大化或还原", 86, ToggleMaximize);
        AddCaptionButton(bar, "最小化", 130, () => WindowState = FormWindowState.Minimized);
        return bar;
    }

    private void AddCaptionButton(Panel bar, string name, int offset, Action click)
    {
        var button = new Button { FlatStyle = FlatStyle.Flat, Text = "", AccessibleName = name,
            BackColor = Chrome, UseVisualStyleBackColor = false, Anchor = AnchorStyles.Top | AnchorStyles.Right, TabStop = false };
        button.FlatAppearance.BorderSize = 0;
        button.FlatAppearance.MouseOverBackColor = name == "关闭" ? Color.MistyRose : Tint;
        button.Paint += (sender, args) =>
        {
            float x = button.Width / 2f, y = button.Height / 2f;
            using (var pen = new Pen(Muted, 1.2f))
            {
                if (name == "最小化") args.Graphics.DrawLine(pen, x - 4, y + 2, x + 4, y + 2);
                else if (name == "关闭")
                {
                    args.Graphics.DrawLine(pen, x - 3.5f, y - 3.5f, x + 3.5f, y + 3.5f);
                    args.Graphics.DrawLine(pen, x - 3.5f, y + 3.5f, x + 3.5f, y - 3.5f);
                }
                else if (WindowState == FormWindowState.Maximized)
                {
                    args.Graphics.DrawLines(pen, new[] { new PointF(x - 1, y - 3), new PointF(x - 1, y - 5),
                        new PointF(x + 5, y - 5), new PointF(x + 5, y + 1), new PointF(x + 3, y + 1) });
                    args.Graphics.DrawRectangle(pen, x - 3, y - 3, 6, 6);
                }
                else args.Graphics.DrawRectangle(pen, x - 3.5f, y - 3.5f, 7, 7);
            }
        };
        button.Click += (sender, args) => click();
        Place(bar, button, bar.Width - offset, 0, 42, 28);
    }

    private void ToggleMaximize()
    {
        if (WindowState == FormWindowState.Maximized) WindowState = FormWindowState.Normal;
        else
        {
            MaximizedBounds = Screen.FromControl(this).WorkingArea;
            WindowState = FormWindowState.Maximized;
        }
        Invalidate(true);
    }

    protected override void WndProc(ref Message message)
    {
        base.WndProc(ref message);
        if (message.Msg != 0x84 || WindowState != FormWindowState.Normal) return;
        long mouse = message.LParam.ToInt64();
        Point point = PointToClient(new Point(unchecked((short)mouse), unchecked((short)(mouse >> 16))));
        bool left = point.X < Padding.Left, right = point.X >= ClientSize.Width - Padding.Right;
        bool top = point.Y < Padding.Top, bottom = point.Y >= ClientSize.Height - Padding.Bottom;
        if (top || bottom) message.Result = new IntPtr(top ? (left ? 13 : right ? 14 : 12) : (left ? 16 : right ? 17 : 15));
        else if (left || right) message.Result = new IntPtr(left ? 10 : 11);
    }

    private Control BuildHeader()
    {
        var header = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        var mark = new Panel { BackColor = Paper };
        mark.Paint += (sender, args) => DrawMark(args.Graphics, new Rectangle(0, 0, mark.Width, mark.Height), Accent);
        Place(header, mark, 0, 25, 44, 44);
        Place(header, TextLabel("视频转动态照片", 18, Ink, true), 53, 17, 360, 36);
        Place(header, TextLabel("先选导出方式，再导出：微信贴图固定每段 3 秒，自定义按填写时长切分", 9, Muted), 54, 54, 560, 22);
        var format = new Panel { Dock = DockStyle.Right, Width = 130 };
        Place(format, TextLabel("Motion Photo", 9, Muted), 5, 35, 88, 26);
        var tag = new SurfacePanel(Tint, 6, false);
        var tagText = TextLabel("JPG", 8.5f, Accent, true);
        tagText.Dock = DockStyle.Fill;
        tagText.TextAlign = ContentAlignment.MiddleCenter;
        tag.Padding = new Padding(2);
        tag.Controls.Add(tagText);
        Place(format, tag, 93, 35, 37, 26);
        header.Controls.Add(format);
        return header;
    }

    private Control BuildWorkspace()
    {
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 318));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.Controls.Add(BuildSettings(), 0, 0);
        grid.Controls.Add(BuildPreview(), 1, 0);
        return grid;
    }

    private Control BuildSettings()
    {
        var panel = new SurfacePanel(White, 13, true) { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 16, 0), Padding = new Padding(8) };
        Place(panel, TextLabel("源视频", 10, Ink, true), 17, 14, 266, 25);
        Place(panel, dropZone, 18, 47, 266, 104);
        var uploadMark = new SurfacePanel(Tint, 8, false);
        uploadMark.Paint += (sender, args) => DrawGlyph(args.Graphics, "video", Accent, uploadMark.Width / 2f, uploadMark.Height / 2f, 18);
        Place(dropZone, uploadMark, 13, 15, 34, 34);
        Place(dropZone, sourceName, 55, 11, 199, 24);
        Place(dropZone, sourceDetails, 55, 34, 199, 20);
        browse.Emphasis = true;
        Place(dropZone, browse, 56, 60, 100, 32);
        paths.SetToolTip(browse, "选择视频（Ctrl+O）");
        Place(panel, Divider(), 18, 167, 266, 1);

        Place(panel, TextLabel("导出方式", 10, Ink, true), 17, 181, 266, 25);
        Place(panel, modeSwitch, 18, 208, 266, 34);
        Place(panel, modeHint, 17, 246, 267, 20);

        seconds.AccessibleName = "每段时长（秒）";
        seconds.BackColor = White;
        seconds.ForeColor = Ink;
        seconds.Font = InterfaceFonts.Create(9);
        var durationField = new SurfacePanel(White, 7, true);
        Place(durationField, seconds, 9, 8, 76, 22);
        durationField.Click += (sender, args) => { if (seconds.Enabled) seconds.Focus(); };
        seconds.Enter += (sender, args) => durationField.Highlight = true;
        seconds.Leave += (sender, args) => durationField.Highlight = false;
        Place(panel, durationField, 18, 268, 94, 34);
        Place(panel, secondUnit, 118, 268, 36, 34);
        Place(panel, estimate, 17, 307, 267, 22);
        Place(panel, Divider(), 18, 333, 266, 1);

        Place(panel, TextLabel("输出目录", 10, Ink, true), 17, 344, 266, 25);
        Place(panel, outputName, 17, 373, 267, 23);
        Place(panel, chooseFolder, 17, 398, 104, 36);

        var actions = new Panel { Dock = DockStyle.Bottom, Height = 62, Padding = new Padding(9, 0, 9, 7) };
        var actionLayout = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 2 };
        actionLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        actionLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 54));
        actionLayout.Padding = new Padding(0, 12, 0, 0);
        var rule = Divider();
        rule.Dock = DockStyle.Top;
        rule.Height = 1;
        export.Dock = cancel.Dock = DockStyle.Fill;
        export.Margin = new Padding(0, 0, 8, 0);
        cancel.Margin = Padding.Empty;
        actionLayout.Controls.Add(export, 0, 0);
        actionLayout.Controls.Add(cancel, 1, 0);
        actions.Controls.Add(actionLayout);
        actions.Controls.Add(rule);
        panel.Controls.Add(actions);
        return panel;
    }

    private Control BuildPreview()
    {
        var panel = new SurfacePanel(White, 13, true) { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(8) };
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = Padding.Empty,
            Padding = new Padding(9, 4, 9, 7) };
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 112));

        var previewHeader = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        var title = TextLabel("导出预览", 10, Ink, true);
        title.Dock = DockStyle.Fill;
        title.Padding = new Padding(0, 0, 0, 7);
        previewCount.Dock = DockStyle.Right;
        previewCount.TextAlign = ContentAlignment.MiddleRight;
        previewCount.Width = 134;
        previewHeader.Controls.Add(title);
        previewHeader.Controls.Add(previewCount);
        grid.Controls.Add(previewHeader, 0, 0);
        var coverHost = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = White };
        cover.Dock = DockStyle.Fill;
        cover.Margin = Padding.Empty;
        coverHost.Controls.Add(cover);
        qrCard.Size = new Size(140, 208);
        qrCard.Click += (sender, args) => ShowQr();
        coverHost.Controls.Add(qrCard);
        coverHost.Resize += (sender, args) => PlaceQrCard(coverHost);
        grid.Controls.Add(coverHost, 0, 1);

        var controls = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        var timelineRow = new Panel { Dock = DockStyle.Top, Height = 57 };
        var timelineTitle = TextLabel("分段时间轴", 9.5f, Ink, true);
        Place(timelineRow, timelineTitle, 0, 12, 120, 24);
        timelineEnd.TextAlign = ContentAlignment.MiddleRight;
        timelineEnd.Dock = DockStyle.Right;
        timelineEnd.Padding = new Padding(0, 11, 0, 0);
        timelineEnd.Width = 205;
        timeline.Dock = DockStyle.Bottom;
        timeline.Height = 18;
        timelineRow.Controls.Add(timelineEnd);
        timelineRow.Controls.Add(timeline);
        controls.Controls.Add(timelineRow);

        results.DropDownStyle = ComboBoxStyle.DropDownList;
        results.FlatStyle = FlatStyle.Flat;
        results.BackColor = Paper;
        results.ForeColor = Ink;
        results.Font = InterfaceFonts.Create(9);
        results.AccessibleName = "已导出的动态照片";
        var resultRow = new Panel { Dock = DockStyle.Bottom, Height = 48 };
        var separator = Divider();
        separator.Dock = DockStyle.Top;
        separator.Height = 1;
        resultRow.Controls.Add(separator);
        Place(resultRow, results, 0, 15, 154, 30);
        var selectLabel = TextLabel("选择片段", 9, DisabledInk);
        Place(resultPlaceholder, selectLabel, 10, 2, 106, 30);
        resultPlaceholder.Paint += (sender, args) => DrawGlyph(args.Graphics, "chevron", DisabledInk,
            resultPlaceholder.Width - 11, resultPlaceholder.Height / 2f, 15);
        Place(resultRow, resultPlaceholder, 0, 11, 154, 36);
        resultPlaceholder.BringToFront();
        Place(resultRow, play, 161, 11, 104, 36);
        openFolder.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        Place(resultRow, openFolder, resultRow.Width - 104, 11, 104, 36);
        controls.Controls.Add(resultRow);
        grid.Controls.Add(controls, 0, 2);
        panel.Controls.Add(grid);
        return panel;
    }

    private Control BuildStatus()
    {
        var footer = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        footer.Paint += (sender, args) =>
        {
            args.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var fill = new SolidBrush(operation == null ? Color.FromArgb(162, 151, 182) : Accent))
                args.Graphics.FillEllipse(fill, 2, (footer.Height - 7) / 2f, 7, 7);
        };
        status.TextChanged += (sender, args) => footer.Invalidate();
        Place(footer, status, 16, 7, 420, 26);
        progress.Anchor = AnchorStyles.Right | AnchorStyles.Top;
        Place(footer, progress, footer.Width - 172, 16, 172, 8);
        progress.Visible = false;
        return footer;
    }

    private void BindDropTarget(Control target)
    {
        target.AllowDrop = true;
        target.DragEnter += (sender, args) =>
        {
            bool accepted = operation == null && args.Data.GetDataPresent(DataFormats.FileDrop);
            args.Effect = accepted ? DragDropEffects.Copy : DragDropEffects.None;
            dropZone.Highlight = accepted;
        };
        target.DragLeave += (sender, args) => dropZone.Highlight = false;
        target.DragDrop += async (sender, args) =>
        {
            dropZone.Highlight = false;
            if (operation != null) return;
            var files = args.Data.GetData(DataFormats.FileDrop) as string[];
            if (files == null || files.Length != 1 || !File.Exists(files[0]))
                SetStatus("请一次拖入一个视频文件。", true);
            else
                await LoadVideo(files[0]);
        };
    }

    private async Task Browse()
    {
        using (var dialog = new OpenFileDialog { Title = "选择要切分的视频", CheckFileExists = true,
            Filter = "视频文件|*.mp4;*.mov;*.mkv;*.avi;*.webm;*.m4v;*.wmv;*.ts;*.mts;*.m2ts;*.flv;*.3gp|所有文件|*.*" })
        {
            if (dialog.ShowDialog(this) == DialogResult.OK)
                await LoadVideo(dialog.FileName);
        }
    }

    private async Task LoadVideo(string file)
    {
        StartOperation("正在读取视频…");
        try
        {
            var token = operation.Token;
            var selectedConverter = MotionPhotoConverter.FromEnvironment();
            VideoInfo selectedVideo = await Task.Run(() => selectedConverter.Inspect(file, token), token);
            converter = selectedConverter;
            sourcePath = file;
            video = selectedVideo;
            outputPath = Path.GetDirectoryName(file);
            sourceName.Text = Path.GetFileName(file);
            sourceName.ForeColor = Ink;
            sourceDetails.Text = FormatDuration(video.Duration) + "  ·  " + video.Width + " × " + video.Height;
            browse.Text = "更换视频";
            paths.SetToolTip(sourceName, file);
            UpdateOutputLabel();
            results.Items.Clear();
            ShowSelection();
            SetStatus("视频已载入，可设置每段时长并导出。", false);
        }
        catch (OperationCanceledException) { SetStatus("已取消读取。", false); }
        catch (Exception error) { ShowError("无法读取视频", error); }
        finally { FinishOperation(); }
    }

    private void PickFolder()
    {
        using (var dialog = new FolderBrowserDialog { Description = "请选择动态照片的保存目录", SelectedPath = outputPath })
        {
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            outputPath = dialog.SelectedPath;
            UpdateOutputLabel();
        }
    }

    private bool WeChatMode { get { return modeSwitch.SelectedIndex == 0; } }

    private void ApplyMode()
    {
        bool custom = !WeChatMode;
        if (custom)
        {
            seconds.Text = customSeconds;
        }
        else
        {
            if (seconds.Enabled) customSeconds = seconds.Text;
            seconds.Text = "3";
        }
        seconds.Enabled = operation == null && custom;
        seconds.ForeColor = custom ? Ink : DisabledInk;
        secondUnit.ForeColor = custom ? Muted : DisabledInk;
        modeHint.ForeColor = custom ? Muted : Accent;
        modeHint.Text = custom
            ? "按填写的秒数切分，末段不足时保留"
            : "固定每段 3 秒，可直接发公众号「贴图」";
        export.Text = custom ? "导出动态照片" : "导出微信贴图";
        UpdateEstimate();
    }

    private async Task Export()
    {
        if (WeChatMode)
        {
            await RunExport(MotionPhotoConverter.WeChatSeconds, "已按微信贴图规则导出 {0} 张（每段 3 秒）。");
            return;
        }
        decimal length;
        if (!TryGetSeconds(out length)) return;
        await RunExport(length, "已导出 {0} 张动态照片。");
    }

    private async Task RunExport(decimal length, string doneFormat)
    {
        StartOperation("正在准备导出…");
        try
        {
            progress.Maximum = MotionPhotoConverter.CountSegments(video.Duration, length);
            progress.Value = 0;
            progress.Visible = true;
            var token = operation.Token;
            var report = new Progress<int>(done =>
            {
                if (!progress.Visible || token.IsCancellationRequested) return;
                progress.Value = done;
                SetStatus(string.Format("正在导出，已处理 {0} / {1} 段…", done, progress.Maximum), false);
            });
            var exported = await Task.Run(() => converter.Export(sourcePath, video, outputPath, length,
                (done, total) => ((IProgress<int>)report).Report(done), token), token);
            results.BeginUpdate();
            try
            {
                results.Items.Clear();
                results.Items.AddRange(exported.ToArray());
                results.SelectedIndex = 0;
            }
            finally { results.EndUpdate(); }
            SetStatus(string.Format(doneFormat, exported.Count), false);
        }
        catch (OperationCanceledException) { SetStatus("导出已取消。", false); }
        catch (Exception error) { ShowError("导出失败", error); }
        finally
        {
            progress.Visible = false;
            FinishOperation();
        }
    }

    private async Task Play()
    {
        var segment = results.SelectedItem as MotionPhotoSegment;
        if (segment == null) return;
        StartOperation("正在准备视频预览…");
        try
        {
            if (previewDirectory == null)
                previewDirectory = Path.Combine(Path.GetTempPath(), "MotionPhoto-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(previewDirectory);
            string target = Path.Combine(previewDirectory, Guid.NewGuid().ToString("N") + ".mp4");
            var token = operation.Token;
            await Task.Run(() => MotionPhotoConverter.ExtractVideo(segment, target, token), token);
            if (token.IsCancellationRequested) return;
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            SetStatus("已在系统播放器中打开片段。", false);
        }
        catch (OperationCanceledException) { SetStatus("已取消预览。", false); }
        catch (Exception error) { ShowError("无法打开片段", error); }
        finally { FinishOperation(); }
    }

    private void OpenResults()
    {
        var segment = results.SelectedItem as MotionPhotoSegment;
        if (segment == null) return;
        try { Process.Start(new ProcessStartInfo(Path.GetDirectoryName(segment.FilePath)) { UseShellExecute = true }); }
        catch (Exception error) { ShowError("无法打开导出目录", error); }
    }

    private void ShowSelection()
    {
        var segment = results.SelectedItem as MotionPhotoSegment;
        cover.SetPhoto(null);
        previewCount.Text = results.Items.Count > 0 ? results.Items.Count + " 张已导出" : "";
        if (segment != null)
        {
            try
            {
                using (var input = Image.FromFile(segment.FilePath))
                    cover.SetPhoto(new Bitmap(input));
            }
            catch (IOException) { }
            catch (ArgumentException) { }
            catch (UnauthorizedAccessException) { }
        }
        paths.SetToolTip(results, segment == null ? null : segment.FilePath);
        UpdateControls();
    }

    private void StartOperation(string message)
    {
        operation = new CancellationTokenSource();
        UpdateControls();
        SetStatus(message, false);
    }

    private void FinishOperation()
    {
        operation.Dispose();
        operation = null;
        UpdateControls();
        if (closeWhenIdle) Close();
    }

    private void Cancel()
    {
        if (operation == null) return;
        operation.Cancel();
        cancel.Enabled = false;
        SetStatus("正在取消…", false);
    }

    private void UpdateControls()
    {
        bool idle = operation == null;
        browse.Enabled = idle;
        chooseFolder.Enabled = idle && video != null;
        modeSwitch.Enabled = idle;
        seconds.Enabled = idle && !WeChatMode;
        cancel.Enabled = !idle && !operation.IsCancellationRequested;
        bool hasResults = results.Items.Count > 0;
        results.Enabled = idle && hasResults;
        resultPlaceholder.Visible = !hasResults;
        results.Width = hasResults ? 222 * resultPlaceholder.Width / 154 : resultPlaceholder.Width;
        results.Left = hasResults ? 0 : -results.Width - 8;
        play.Left = results.Width + 7 * resultPlaceholder.Width / 154;
        play.Enabled = idle && results.SelectedItem != null;
        openFolder.Enabled = play.Enabled;
        UpdateEstimate();
    }

    private void UpdateEstimate()
    {
        bool wechat = WeChatMode;
        decimal length = 0;
        bool valid = wechat || TryGetSeconds(out length);
        if (wechat) length = MotionPhotoConverter.WeChatSeconds;
        decimal count = video == null || !valid ? 0 : Math.Ceiling(video.Duration / length);
        bool ready = operation == null && video != null;
        export.Enabled = ready && valid && count > 0 && count < int.MaxValue;
        estimate.ForeColor = valid ? Muted : Color.FromArgb(155, 43, 35);
        estimate.Text = !valid ? "请输入 0.1 至 3600 秒"
            : video == null ? "未导入视频，导入后即可导出"
            : "预计导出 " + count.ToString("0") + " 张" + (wechat ? "，每段 3 秒" : "，保留末段");

        var firstExport = results.Items.Count == 0 ? null : results.Items[0] as MotionPhotoSegment;
        decimal total = video == null ? 0 : video.Duration;
        decimal step = firstExport == null ? (valid ? length : 0) : firstExport.End;
        var selection = results.SelectedItem as MotionPhotoSegment;
        timelineEnd.Text = selection != null ? FormatDuration(selection.Start) + " – " + FormatDuration(selection.End)
            : total == 0 ? "暂无片段" : FormatDuration(total);
        timeline.SetSegments(total, step, results.SelectedIndex);
    }

    private bool TryGetSeconds(out decimal value)
    {
        string text = seconds.Text.Trim();
        return (decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.CurrentCulture, out value) ||
            decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value)) &&
            value >= 0.1m && value <= 3600m;
    }

    private void UpdateOutputLabel()
    {
        outputName.Text = outputPath;
        outputName.ForeColor = Ink;
        paths.SetToolTip(outputName, outputPath);
    }

    private void PlaceQrCard(Control host)
    {
        int x = host.ClientSize.Width - qrCard.Width - 14;
        int y = host.ClientSize.Height - qrCard.Height - 12;
        qrCard.Location = new Point(Math.Max(6, x), Math.Max(6, y));
        qrCard.BringToFront();
    }

    private void ShowQr()
    {
        using (var dialog = new QrDialog())
            dialog.ShowDialog(this);
    }

    private void SetStatus(string message, bool error)
    {
        status.Text = message;
        status.ForeColor = error ? Color.FromArgb(155, 43, 35) : Muted;
    }

    private void ShowError(string action, Exception error)
    {
        if (closeWhenIdle) return;
        SetStatus(action + "。", true);
        string message = error.Message.Length > 1800 ? error.Message.Substring(0, 1800) + "…" : error.Message;
        MessageBox.Show(this, message, action, MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private static string FormatDuration(decimal value)
    {
        var time = TimeSpan.FromSeconds((double)value);
        return time.TotalHours >= 1 ? (long)time.TotalHours + time.ToString(@"\:mm\:ss\.fff") : time.ToString(@"mm\:ss\.fff");
    }

    private static Label TextLabel(string text, float size, Color color, bool bold = false)
    {
        return new Label { Text = text, Font = InterfaceFonts.Create(size, bold),
            ForeColor = color, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, UseMnemonic = false };
    }

    private static Control Divider() { return new Panel { BackColor = Line }; }

    private static void Place(Control parent, Control child, int x, int y, int width, int height)
    {
        child.Bounds = new Rectangle(x, y, width, height);
        parent.Controls.Add(child);
    }

    private static GraphicsPath Rounded(RectangleF bounds, float radius)
    {
        float diameter = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
        var path = new GraphicsPath();
        if (diameter <= 0) return path;
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static void DrawMark(Graphics graphics, Rectangle bounds, Color fallback)
    {
        Image mark = Brand.Mark;
        if (mark == null)
        {
            DrawGlyph(graphics, "frames", fallback, bounds.X + bounds.Width / 2f, bounds.Y + bounds.Height / 2f, bounds.Width * 0.7f);
            return;
        }
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        graphics.DrawImage(mark, bounds);
    }

    private static void DrawGlyph(Graphics graphics, string kind, Color color, float x, float y, float size)
    {
        GraphicsState state = graphics.Save();
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.TranslateTransform(x - size / 2, y - size / 2);
        graphics.ScaleTransform(size / 24, size / 24);
        using (var pen = new Pen(color, size > 40 ? 0.8f : 1.6f))
        {
            pen.StartCap = pen.EndCap = LineCap.Round;
            pen.LineJoin = LineJoin.Round;
            switch (kind)
            {
                case "upload":
                case "export":
                    bool up = kind == "upload";
                    graphics.DrawLine(pen, 12, 4, 12, 15);
                    graphics.DrawLines(pen, new[] { new Point(8, up ? 8 : 11), new Point(12, up ? 4 : 15), new Point(16, up ? 8 : 11) });
                    graphics.DrawLines(pen, new[] { new Point(4, 14), new Point(4, 20), new Point(20, 20), new Point(20, 14) });
                    break;
                case "folder":
                    graphics.DrawPolygon(pen, new[] { new Point(3, 5), new Point(9, 5), new Point(11, 8),
                        new Point(21, 8), new Point(21, 19), new Point(3, 19) });
                    break;
                case "play":
                    graphics.DrawPolygon(pen, new[] { new Point(7, 4), new Point(7, 20), new Point(20, 12) });
                    break;
                case "chevron":
                    graphics.DrawLines(pen, new[] { new Point(6, 9), new Point(12, 15), new Point(18, 9) });
                    break;
                case "frames":
                    graphics.DrawLines(pen, new[] { new Point(5, 8), new Point(5, 3), new Point(22, 3), new Point(22, 15), new Point(18, 15) });
                    goto case "video";
                case "video":
                    using (var outline = Rounded(new RectangleF(2, 8, 16, 12), 2))
                        graphics.DrawPath(pen, outline);
                    graphics.DrawPolygon(pen, new[] { new PointF(8, 11), new PointF(8, 17), new PointF(13, 14) });
                    break;
            }
        }
        graphics.Restore(state);
    }

    private sealed class SurfacePanel : Panel
    {
        private readonly int radius;
        private readonly bool border;
        private bool highlight;
        public bool Dashed { get; set; }

        public SurfacePanel(Color fill, int radius, bool border)
        {
            BackColor = fill;
            this.radius = radius;
            this.border = border;
            DoubleBuffered = true;
            ResizeRedraw = true;
        }

        public bool Highlight
        {
            set
            {
                if (highlight == value) return;
                highlight = value;
                Invalidate();
            }
        }

        protected override void OnPaintBackground(PaintEventArgs args)
        {
            args.Graphics.Clear(Parent == null ? Paper : Parent.BackColor);
            args.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Rounded(new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f), radius))
            using (var fill = new SolidBrush(BackColor))
            using (var pen = new Pen(highlight ? Accent : Dashed ? Color.FromArgb(190, 173, 247) : Line, highlight ? 2 : 1))
            {
                args.Graphics.FillPath(fill, path);
                if (Dashed && !highlight) pen.DashPattern = new[] { 2f, 2f };
                if (border) args.Graphics.DrawPath(pen, path);
            }
        }
    }

    private sealed class ModeSwitch : Control
    {
        private readonly string[] options;
        private int selected;
        private int hoverIndex = -1;

        public ModeSwitch(params string[] options)
        {
            this.options = options;
            AccessibleRole = AccessibleRole.Pane;
            AccessibleName = "导出方式";
            Cursor = Cursors.Hand;
            TabStop = true;
            SetStyle(ControlStyles.Selectable | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint, true);
            MouseMove += (sender, args) =>
            {
                int index = HitTest(args.Location);
                if (index == hoverIndex) return;
                hoverIndex = index;
                Invalidate();
            };
            MouseLeave += (sender, args) => { hoverIndex = -1; Invalidate(); };
            MouseDown += (sender, args) =>
            {
                if (args.Button != MouseButtons.Left || !Enabled) return;
                Focus();
                int index = HitTest(args.Location);
                if (index >= 0) Select(index);
            };
            KeyDown += (sender, args) =>
            {
                if (args.KeyCode == Keys.Left) { Select(Math.Max(0, selected - 1)); args.SuppressKeyPress = true; }
                else if (args.KeyCode == Keys.Right) { Select(Math.Min(options.Length - 1, selected + 1)); args.SuppressKeyPress = true; }
            };
        }

        public event EventHandler SelectionChanged;

        public int SelectedIndex
        {
            get { return selected; }
            set { Select(value); }
        }

        private void Select(int index)
        {
            if (index < 0 || index >= options.Length || index == selected) return;
            selected = index;
            AccessibleDescription = options[index];
            Invalidate();
            var changed = SelectionChanged;
            if (changed != null) changed(this, EventArgs.Empty);
        }

        private int HitTest(Point point)
        {
            if (Width <= 0) return -1;
            float segment = (Width - 6f) / options.Length;
            int index = (int)Math.Floor((point.X - 3f) / segment);
            return index < 0 || index >= options.Length ? -1 : index;
        }

        protected override void OnGotFocus(EventArgs args) { base.OnGotFocus(args); Invalidate(); }
        protected override void OnLostFocus(EventArgs args) { base.OnLostFocus(args); Invalidate(); }

        protected override void OnPaint(PaintEventArgs args)
        {
            Graphics graphics = args.Graphics;
            graphics.Clear(Parent == null ? White : Parent.BackColor);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var frame = Rounded(new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f), 7))
            using (var fill = new SolidBrush(Color.FromArgb(246, 244, 249)))
            using (var edge = new Pen(Focused && ShowFocusCues ? Accent : Line, Focused && ShowFocusCues ? 2 : 1))
            {
                graphics.FillPath(fill, frame);
                graphics.DrawPath(edge, frame);
            }

            float segment = (Width - 6f) / options.Length;
            for (int index = 0; index < options.Length; index++)
            {
                var bounds = new RectangleF(3f + index * segment, 3f, segment, Height - 6f);
                bool active = index == selected;
                Color surface = active ? (Enabled ? Accent : Tint) : Enabled && index == hoverIndex ? White : Color.FromArgb(246, 244, 249);
                using (var tile = Rounded(bounds, 5))
                using (var brush = new SolidBrush(surface))
                    graphics.FillPath(brush, tile);

                Color text = !Enabled ? (active ? Accent : DisabledInk) : active ? White : Muted;
                using (var font = InterfaceFonts.Create(9, active))
                    TextRenderer.DrawText(graphics, options[index], font, Rectangle.Round(bounds), text,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                        TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            }
        }
    }

    private sealed class ActionButton : Button
    {
        private readonly bool primary;
        private readonly string glyph;
        private bool hover;
        private bool pressed;
        public bool Emphasis { get; set; }

        public ActionButton(string text, string glyph = null, bool primary = false)
        {
            Text = text;
            this.glyph = glyph;
            this.primary = primary;
            FlatStyle = FlatStyle.Flat;
            UseVisualStyleBackColor = false;
            Font = InterfaceFonts.Create(primary ? 10.5f : 9, primary);
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            MouseEnter += (sender, args) => { hover = true; Invalidate(); };
            MouseLeave += (sender, args) => { hover = false; Invalidate(); };
            MouseDown += (sender, args) => { pressed = args.Button == MouseButtons.Left; Invalidate(); };
            MouseCaptureChanged += (sender, args) => { pressed = false; Invalidate(); };
        }

        protected override void OnPaint(PaintEventArgs args)
        {
            Graphics graphics = args.Graphics;
            graphics.Clear(Parent == null ? White : Parent.BackColor);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Color fill = !Enabled ? (primary ? Tint : Color.FromArgb(246, 244, 249)) : primary ? (hover || pressed ? AccentDeep : Accent) :
                pressed ? Tint : hover ? Paper : White;
            Color text = !Enabled ? DisabledInk : primary ? White : Emphasis ? Accent : Ink;
            Color edge = Focused && ShowFocusCues ? Accent : primary ? fill : Line;
            using (var path = Rounded(new RectangleF(1, 1, Width - 2, Height - 2), 7))
            using (var brush = new SolidBrush(fill))
            using (var pen = new Pen(edge, Focused && ShowFocusCues ? 2 : 1))
            {
                graphics.FillPath(brush, path);
                graphics.DrawPath(pen, path);
            }

            float scale = graphics.DpiX / 96f;
            int iconSize = glyph == null ? 0 : (int)(16 * scale);
            int gap = glyph == null ? 0 : (int)(5 * scale);
            const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine |
                TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;
            int textWidth = TextRenderer.MeasureText(graphics, Text, Font, Size.Empty, flags).Width;
            int start = Math.Max(4, (Width - textWidth - iconSize - gap) / 2);
            if (glyph != null)
                DrawGlyph(graphics, glyph, text, start + iconSize / 2f, Height / 2f, iconSize);
            TextRenderer.DrawText(graphics, Text, Font, new Rectangle(start + iconSize + gap, 0, Math.Max(0, Width - start - iconSize - gap), Height),
                text, flags | TextFormatFlags.EndEllipsis);
            if (Focused && ShowFocusCues && primary && Enabled)
                ControlPaint.DrawFocusRectangle(graphics, new Rectangle(5, 5, Width - 10, Height - 10), White, Accent);
        }
    }

    private sealed class SegmentTrack : Control
    {
        private decimal total;
        private decimal step;
        private int selected;

        public SegmentTrack()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
            AccessibleName = "分段时间轴";
        }

        public void SetSegments(decimal duration, decimal interval, int index)
        {
            total = duration;
            step = interval;
            selected = index;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs args)
        {
            var graphics = args.Graphics;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float height = Math.Max(6, Height - 6);
            using (var background = new SolidBrush(total == 0 ? Color.FromArgb(236, 231, 243) : Tint))
            using (var active = new SolidBrush(Accent))
            using (var gap = new Pen(White, 2))
            using (var track = Rounded(new RectangleF(0, 2, Width, height), 4))
            {
                graphics.FillPath(background, track);
                if (total == 0 || step == 0 || Width == 0) return;
                if (selected >= 0)
                {
                    decimal start = selected * step;
                    float left = (float)(start * Width / total);
                    float right = (float)(Math.Min(total, start + step) * Width / total);
                    using (var section = Rounded(new RectangleF(left, 2, right - left, height), 4))
                        graphics.FillPath(active, section);
                }
                if (step * Width / total < 7) return;
                for (decimal time = step; time < total; time += step)
                {
                    float x = (float)(time * Width / total);
                    graphics.DrawLine(gap, x, 2, x, 2 + height);
                }
            }
        }
    }

    private sealed class ProgressView : Control
    {
        private int value;
        public int Maximum { get; set; }
        public int Value { get { return value; } set { this.value = value; Invalidate(); } }

        public ProgressView()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
            AccessibleRole = AccessibleRole.ProgressBar;
            AccessibleName = "导出进度";
        }

        protected override void OnPaint(PaintEventArgs args)
        {
            args.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var track = Rounded(ClientRectangle, 4))
            using (var background = new SolidBrush(Line))
            using (var fill = new SolidBrush(Accent))
            {
                args.Graphics.FillPath(background, track);
                if (Maximum == 0 || value == 0) return;
                using (var progress = Rounded(new RectangleF(0, 0, Width * (float)value / Maximum, Height), 4))
                    args.Graphics.FillPath(fill, progress);
            }
        }
    }

    private sealed class CoverView : Control
    {
        private Image photo;

        public CoverView()
        {
            AccessibleName = "动态照片封面";
            DoubleBuffered = true;
            ResizeRedraw = true;
        }

        public void SetPhoto(Image image)
        {
            if (photo != null) photo.Dispose();
            photo = image;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs args)
        {
            var graphics = args.Graphics;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var frame = Rounded(new RectangleF(0, 0, Width, Height), 8))
            using (var background = new SolidBrush(Canvas))
            {
                graphics.FillPath(background, frame);
                graphics.SetClip(frame);
            }

            if (photo == null)
            {
                PaintEmpty(graphics);
                return;
            }
            float scale = Math.Min((float)Width / photo.Width, (float)Height / photo.Height);
            float width = photo.Width * scale;
            float height = photo.Height * scale;
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.DrawImage(photo, (Width - width) / 2, (Height - height) / 2, width, height);
        }

        private void PaintEmpty(Graphics graphics)
        {
            float scale = graphics.DpiX / 96f;
            int center = (int)(Height / 2f);
            using (var outline = new Pen(Color.FromArgb(107, 94, 139)))
            using (var tileFill = new SolidBrush(Color.FromArgb(41, 34, 62)))
            using (var tileEdge = new Pen(Color.FromArgb(71, 57, 103)))
            using (var title = InterfaceFonts.Create(11.5f, true))
            using (var hint = InterfaceFonts.Create(9))
            {
                float inset = 17 * scale;
                float corner = 15 * scale;
                for (int i = 0; i < 4; i++)
                {
                    int dx = (i % 2 == 0) ? 1 : -1;
                    int dy = (i < 2) ? 1 : -1;
                    float x = dx == 1 ? inset : Width - inset;
                    float y = dy == 1 ? inset : Height - inset;
                    graphics.DrawLines(outline, new[] { new PointF(x + corner * dx, y), new PointF(x, y), new PointF(x, y + corner * dy) });
                }
                float size = 62 * scale;
                float tileY = center - 62 * scale;
                using (var tile = Rounded(new RectangleF((Width - size) / 2f, tileY, size, size), 15 * scale))
                {
                    graphics.FillPath(tileFill, tile);
                    graphics.DrawPath(tileEdge, tile);
                }
                DrawGlyph(graphics, "frames", Color.FromArgb(194, 174, 252), Width / 2f, tileY + size / 2, 30 * scale);
                TextRenderer.DrawText(graphics, "还没有动态照片", title,
                    new Rectangle(0, center + (int)(14 * scale), Width, (int)(25 * scale)), White, TextFormatFlags.HorizontalCenter);
                TextRenderer.DrawText(graphics, "导出后可在此查看封面并播放片段", hint,
                    new Rectangle(0, center + (int)(43 * scale), Width, (int)(22 * scale)), Color.FromArgb(201, 188, 220), TextFormatFlags.HorizontalCenter);
            }
        }
    }

    // 右下角常驻的公众号二维码卡：点击弹出大图
    private sealed class QrCard : Control
    {
        private bool hover;

        public QrCard()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.Selectable, true);
            Cursor = Cursors.Hand;
            BackColor = White;
            TabStop = true;
            AccessibleRole = AccessibleRole.PushButton;
            AccessibleName = "关注公众号二维码";
            MouseEnter += (sender, args) => { hover = true; Invalidate(); };
            MouseLeave += (sender, args) => { hover = false; Invalidate(); };
        }

        protected override void OnPaint(PaintEventArgs args)
        {
            Graphics graphics = args.Graphics;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            RectangleF bounds = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            using (var path = Rounded(bounds, 12))
            using (var fill = new SolidBrush(White))
            using (var pen = new Pen(hover ? Accent : Line, hover ? 2f : 1f))
            {
                graphics.FillPath(fill, path);
                graphics.DrawPath(pen, path);
            }

            const int pad = 9;
            int side = Width - pad * 2;
            Image code = Brand.Qr;
            if (code != null)
            {
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                graphics.DrawImage(code, new Rectangle(pad, pad, side, side));
            }

            int top = pad + side + 8;
            using (var title = InterfaceFonts.Create(9.5f, true))
            using (var name = InterfaceFonts.Create(8.5f))
            using (var hint = InterfaceFonts.Create(7.5f))
            {
                TextRenderer.DrawText(graphics, "关注公众号", title,
                    new Rectangle(0, top, Width, 20), Ink, TextFormatFlags.HorizontalCenter);
                TextRenderer.DrawText(graphics, "皮皮陈工作室", name,
                    new Rectangle(0, top + 22, Width, 18), Muted, TextFormatFlags.HorizontalCenter);
                TextRenderer.DrawText(graphics, "点击放大", hint,
                    new Rectangle(0, top + 44, Width, 16), Color.FromArgb(150, 145, 170), TextFormatFlags.HorizontalCenter);
            }
        }
    }

    // 二维码大图：无边框窗口，点击任意处或按 Esc 关闭
    private sealed class QrDialog : Form
    {
        private const int CodeSize = 376;

        public QrDialog()
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            BackColor = White;
            DoubleBuffered = true;
            KeyPreview = true;
            Font = InterfaceFonts.Create(9);
            ClientSize = new Size(CodeSize + 64, CodeSize + 132);
        }

        protected override void OnPaint(PaintEventArgs args)
        {
            Graphics graphics = args.Graphics;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var border = new Pen(Line))
                graphics.DrawRectangle(border, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);

            using (var title = InterfaceFonts.Create(13, true))
            using (var hint = InterfaceFonts.Create(9))
            {
                TextRenderer.DrawText(graphics, "关注公众号 · 皮皮陈工作室", title,
                    new Rectangle(0, 20, ClientSize.Width, 30), Ink, TextFormatFlags.HorizontalCenter);
                TextRenderer.DrawText(graphics, "使用技巧、版本更新都在这里", hint,
                    new Rectangle(0, 50, ClientSize.Width, 22), Muted, TextFormatFlags.HorizontalCenter);
            }

            Image code = Brand.Qr;
            var box = new Rectangle((ClientSize.Width - CodeSize) / 2, 80, CodeSize, CodeSize);
            if (code != null)
            {
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                graphics.DrawImage(code, box);
            }

            using (var hint = InterfaceFonts.Create(8.5f))
                TextRenderer.DrawText(graphics, "点击任意处关闭（Esc）", hint,
                    new Rectangle(0, ClientSize.Height - 38, ClientSize.Width, 20), DisabledInk, TextFormatFlags.HorizontalCenter);
        }

        protected override void OnClick(EventArgs args)
        {
            base.OnClick(args);
            Close();
        }

        protected override bool ProcessCmdKey(ref Message message, Keys key)
        {
            if (key == Keys.Escape) { Close(); return true; }
            return base.ProcessCmdKey(ref message, key);
        }
    }
}
