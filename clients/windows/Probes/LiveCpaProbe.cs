using System.Diagnostics;
using System.Drawing.Imaging;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

sealed partial class Realtime
{
    const string FirstCpaPrompt = "这是副屏连线验收测试。请不要移动鼠标、不要点击、不要按键盘。请只用 text1 在屏幕中间偏下位置 (500, 620) 用中文回复“副屏连线测试一”，然后立刻结束任务。";
    const string SecondCpaPrompt = "继续副屏验收测试。请不要移动鼠标、不要点击、不要按键盘。请只在完全相同的坐标 (500, 620) 用 text1 用中文回复“同坐标原地替换成功”，然后立刻结束任务。";

    // Start opens an interactive setup dialog if Load fails. Pin the saved file across both reads
    // and use the credential store's own DPAPI validation without duplicating its format here.
    static Func<string, string> StartSavedCpa()
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Windive-CPA", "connection.bin");
        if (!File.Exists(path)) throw new FileNotFoundException("CPA connection.bin is missing. Save the CPA connection first.");
        using var pin = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var load = typeof(CpaConnection).GetMethod("Load", BindingFlags.Static | BindingFlags.NonPublic);
        if (load?.Invoke(null, null) is not string[] { Length: 2 } fields)
            throw new InvalidDataException("Cannot validate the saved CPA connection for the current Windows user.");
        if (!CpaConnection.Start()) throw new InvalidOperationException("CPA startup failed with the saved connection.");
        if (Environment.GetEnvironmentVariable("WINDIVE_LIVE_CPA_ENDPOINT") is { Length: > 0 } expected &&
            CpaConnection.Signal != CpaConnection.Normalize(expected))
            throw new InvalidOperationException("The saved CPA endpoint does not match WINDIVE_LIVE_CPA_ENDPOINT.");
        return text => Regex.Replace(text.Replace(fields[1], "[redacted]", StringComparison.Ordinal),
            @"(?i)(?:authorization\s*[:=]|bearer\s+|api[-_ ]?key\s*[:=])[^\r\n]*", "[redacted]");
    }

    sealed class ProbeInkPointer : IInkPointerSource
    {
        public Point Place => new(-30000, -30000);
        public bool Pressed => false;
        public bool Modified => false;
    }

    static int RunLiveCpaProbe(string directory)
    {
        var output = Directory.CreateDirectory(directory).FullName;
        var report = new LiveCpaReport();
        var stderr = Console.Error;
        // Only the sanitized failure goes to stderr. Transport diagnostics can include remote text.
        Console.SetError(TextWriter.Null);
        Func<string, string> clean = text => text;
        void Fail(Exception error) => report.Error ??= clean(error.GetBaseException().Message);
        void UiFailure(object sender, ThreadExceptionEventArgs e) => Fail(e.Exception);
        try
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += UiFailure;
            Application.EnableVisualStyles();
            var target = ProbeDisplay.Target();
            report.Display = target.DeviceName;
            clean = StartSavedCpa();
            foreach (string file in new[] { "NativeVideo.exe", "windive-rtc.exe" })
                if (!File.Exists(Path.Combine(AppContext.BaseDirectory, file))) throw new FileNotFoundException($"Missing {file} beside OpenSkydive.exe.");
            setup = null;
            MeasureLatency = false;
            SessionController.Prompts = new PromptHistory(PromptHistory.DefaultStore);
            // Process-local preferences prevent thumbnail capture, pointer following and recording.
            runSettings = new RunSettings([]);
            Settings.Set("multiDisplay", false);
            Settings.Set("offerInk", true);
            Settings.Set("saveVideo", false);
            Settings.Set("saveVoiceAudio", false);
            Settings.Set("rememberPrompts", SessionController.Prompts.Enabled);
            if (Settings.MultiDisplay || Settings.Flag("saveVideo") || Settings.Flag("saveVoiceAudio"))
                throw new InvalidOperationException("Live CPA requires single-display video without recording.");

            using var loop = new ApplicationContext();
            using var dispatcher = new Control();
            _ = dispatcher.Handle;
            dispatcher.BeginInvoke(new Action(async () =>
            {
                Realtime? window = null;
                try
                {
                    for (int turn = 1; turn <= 2; turn++)
                    {
                        var record = turn == 1 ? report.Turn1 : report.Turn2;
                        var clock = Stopwatch.StartNew();
                        if (window == null || !window.controller.Running)
                        {
                            // A server hangup ends this controller permanently. Carry the real ink
                            // across the same detach/attach boundary used by native Restart.
                            var annotations = window?.controller.KeepAnnotations();
                            window?.Dispose();
                            window = new Realtime(["--realtime"], null, probe: false, kept: annotations, liveProbe: true);
                            window.controller.Annotations.Closing.Pointer = new ProbeInkPointer();
                            window.controller.Annotations.Screens = () => Screen.AllScreens
                                .Where(s => !s.Primary && s.DeviceName == target.DeviceName && s.Bounds == target.Bounds)
                                .Select(s => (MonitorIdentity.Of(s.DeviceName), s.Bounds));
                            window.CheckLiveDisplay();
                            ProbeDisplay.Check(window);
                            window.Show();
                        }
                        await window.RunLiveTurn(turn, record, report, output, clock, clean);
                    }
                }
                catch (Exception error) { Fail(error); }
                finally
                {
                    try
                    {
                        if (window != null && !window.IsDisposed)
                        {
                            var session = window.controller;
                            session.RequestExit(StopCause.Quit);
                            var shutdown = Stopwatch.StartNew();
                            while (session.Running && shutdown.ElapsedMilliseconds < 5000)
                            {
                                try { LiveForms(); }
                                catch (Exception error) { Fail(error); }
                                await Task.Delay(50);
                            }
                            if (session.Running) throw new TimeoutException("CPA shutdown exceeded 5 seconds.");
                        }
                    }
                    catch (Exception error) { Fail(error); }
                    finally
                    {
                        try { window?.Dispose(); }
                        catch (Exception error) { Fail(error); }
                        loop.ExitThread();
                    }
                }
            }));
            Application.Run(loop);
            if (!report.Success && report.Error == null) report.Error = "CPA probe stopped before both turns completed.";
        }
        catch (Exception error) { Fail(error); }
        finally
        {
            Application.ThreadException -= UiFailure;
            Console.SetError(stderr);
        }
        if (report.Error != null) Console.Error.WriteLine(report.Error);
        File.WriteAllText(Path.Combine(output, "live-summary.json"), JsonSerializer.Serialize(report,
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true }), new UTF8Encoding(false));
        return report.Success ? 0 : 1;
    }

    sealed class LiveCpaReport
    {
        public string? Display { get; set; }
        public string? Error { get; set; }
        public LiveTurn Turn1 { get; } = new();
        public LiveTurn Turn2 { get; } = new();
        public bool SameSession => Turn1.SessionId != null && Turn1.SessionId == Turn2.SessionId;
        public bool Success => Error == null && Turn1.Completed && Turn2.Completed;
    }

    sealed class LiveTurn
    {
        public long ElapsedMs { get; set; }
        public bool Live { get; set; }
        public bool HasFrame { get; set; }
        public string? SessionId { get; set; }
        public bool TaskEnded { get; set; }
        public bool Completed { get; set; }
        public string? Status { get; set; }
        public int DesktopMarkCount { get; set; }
        public object[] Marks { get; set; } = [];
        public object[] Forms { get; set; } = [];
    }

    void CheckLiveDisplay()
    {
        var target = ProbeDisplay.Target();
        if (!liveProbe || Settings.MultiDisplay || ChosenDisplay() is not { Primary: false } selected ||
            selected.DeviceName != target.DeviceName || selected.Bounds != target.Bounds ||
            controller.Running && (controller.Bounds != target.Bounds || !controller.DisplayCurrent()) ||
            controller.Inspection?.Source is { } video && (video.DeviceName != target.DeviceName ||
                video.Bounds != target.Bounds || video.Layout != null))
            throw new InvalidOperationException("CPA probe no longer has exclusive single-display routing to DISPLAY1.");
    }

    static object[] LiveForms()
    {
        var display = ProbeDisplay.Target().Bounds;
        return Application.OpenForms.Cast<Form>().Where(f => f.Visible && !f.IsDisposed).Select(form =>
        {
            if (!GetWindowRect(form.Handle, out var rect) || !display.Contains(rect.Bounds))
                throw new InvalidOperationException($"{form.GetType().Name} outside DISPLAY1: {rect.Bounds}.");
            if (form.ContainsFocus || GetForegroundWindow() == form.Handle)
                throw new InvalidOperationException($"{form.GetType().Name} unexpectedly acquired focus.");
            return (object)new { name = form.GetType().Name, bounds = rect.Bounds };
        }).ToArray();
    }

    async Task RunLiveTurn(int turn, LiveTurn record, LiveCpaReport report, string output, Stopwatch clock,
        Func<string, string> clean)
    {
        var ink = controller.Annotations;
        bool interrupted = false, working = false;
        void Ended(bool completed)
        {
            record.TaskEnded = true;
            interrupted |= !completed;
        }
        void Observe()
        {
            record.ElapsedMs = clock.ElapsedMilliseconds;
            record.Live |= controller.Live;
            record.HasFrame |= controller.HasFrame;
            if ((controller.SessionId ?? controller.SessionID) is { Length: > 0 } id) record.SessionId = clean(id);
            record.Status = clean(status.Text);
            record.DesktopMarkCount = ink.DesktopMarkCount;
            record.Forms = LiveForms();
            CheckLiveDisplay();
            if (report.Error != null) throw new InvalidOperationException(report.Error);
            if (controller.SignalError != null || controller.Stopping && controller.Result != 0 || interrupted)
                throw new InvalidOperationException($"Turn {turn} {(interrupted ? "interrupted" : "failed")}: {controller.SignalError ?? record.Status}");
        }
        static string? Hex(Color? color) => color is { } c ? $"#{c.ToArgb():X8}" : null;
        string?[] Texts() => ink.Desktop?.Marks.Select(m => m.Text).ToArray() ?? [];
        var before = Texts();
        controller.TaskEnded += Ended;
        try
        {
            Observe();
            string text = turn == 1 ? FirstCpaPrompt : SecondCpaPrompt;
            if (controller.CanSubmit)
            {
                Submit(text, reopen: false);
                if (!Working && !record.TaskEnded && hasNotice)
                    throw new InvalidOperationException($"Follow-up submission failed: {clean(status.Text)}");
            }
            else if (!controller.Running) Begin(voiceSession: false, text: text);
            else throw new InvalidOperationException($"Turn {turn}: the active session cannot accept a follow-up.");
            long? settledAt = null;
            var lastTexts = before;
            while (clock.Elapsed < TimeSpan.FromSeconds(75))
            {
                Observe();
                working |= Working && controller.CanSubmit;
                bool done = record.TaskEnded || working && !Working && (controller.CanSubmit || controller.Stopping && controller.Result == 0);
                if (!controller.Running && !done)
                    throw new InvalidOperationException($"Turn {turn} ended before task completion: {record.Status}");
                var currentTexts = Texts();
                if (!currentTexts.SequenceEqual(lastTexts))
                {
                    lastTexts = currentTexts;
                    settledAt = null;
                }
                bool ready = record.Live && record.HasFrame && record.SessionId != null &&
                    record.DesktopMarkCount > 0 && ink.Desktop is { Playing: false } && !currentTexts.SequenceEqual(before) &&
                    (done || controller.State.Execution == "idle" && controller.CanSubmit) &&
                    (!controller.Running || controller.CanSubmit) && !controller.IceDisconnected;
                int waitMs = done ? 1200 : 3000;
                if (!ready) settledAt = null;
                else if (clock.ElapsedMilliseconds - (settledAt ??= clock.ElapsedMilliseconds) >= waitMs)
                {
                    CaptureLiveScreen(Path.Combine(output, $"live-turn{turn}.png"));
                    Observe();
                    if (record.DesktopMarkCount == 0 || ink.Desktop is not { Playing: false })
                        throw new InvalidOperationException($"Turn {turn}: ink changed during capture.");
                    record.Completed = true;
                    return;
                }
                await Task.Delay(100);
            }
            throw new TimeoutException($"Turn {turn} exceeded 75 seconds. Live={record.Live}, frame={record.HasFrame}, " +
                $"session={record.SessionId != null}, taskEnded={record.TaskEnded}, working={Working}, seenWorking={working}, " +
                $"canSubmit={controller.CanSubmit}, task={controller.State.Task}, exec={controller.State.Execution}, " +
                $"marks={record.DesktopMarkCount}, playing={ink.Desktop?.Playing}, status={record.Status}");
        }
        finally
        {
            controller.TaskEnded -= Ended;
            record.ElapsedMs = clock.ElapsedMilliseconds;
            record.Status = clean(status.Text);
            record.DesktopMarkCount = ink.DesktopMarkCount;
            record.Marks = ink.Desktop?.Marks.Select(m => (object)new
            {
                id = m.Id == null ? null : clean(m.Id), text = m.Text == null ? null : clean(m.Text),
                points = m.Points.Select(p => new[] { p.X, p.Y }).ToArray(), bounds = m.Bounds,
                autoBubble = m.AutoBubble, stroke = Hex(m.Stroke), fill = Hex(m.Fill)
            }).ToArray() ?? [];
        }
    }

    [DllImport("user32.dll")]
    static extern nint GetDC(nint window);
    [DllImport("user32.dll")]
    static extern int ReleaseDC(nint window, nint dc);
    [DllImport("dwmapi.dll")]
    static extern int DwmFlush();

    void SetLiveSharing(bool include)
    {
        WindowCapturePolicy.IncludeOwnWindows = include;
        bool shared = ((ISessionHost)this).ApplySharingPolicy(); // includes the notice and submission overlay
        if (pill is { IsDisposed: false, IsHandleCreated: true }) shared &= pill.CanShow();
        foreach (var rim in Application.OpenForms.OfType<RimWindow>()) shared &= rim.EnsureCapturePolicy();
        controller.Annotations.RefreshSharing();
        if (!shared || Application.OpenForms.Cast<Form>().Any(f => f.Visible &&
            WindowCapturePolicy.Affinity(f) != (include ? 0u : 0x11u)))
            throw new IOException($"Cannot apply capture policy (include={include}) to all CPA windows.");
    }

    void CaptureLiveScreen(string file)
    {
        var area = ProbeDisplay.Target().Bounds;
        using var image = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppRgb);
        bool wasIncluded = WindowCapturePolicy.IncludeOwnWindows;
        try
        {
            SetLiveSharing(true);
            Application.DoEvents();
            Marshal.ThrowExceptionForHR(DwmFlush());
            CheckLiveDisplay();
            LiveForms();
            if (!Application.OpenForms.OfType<AnnotationOverlay>().Any(f => f.Visible && f.Target == area))
                throw new InvalidOperationException("No visible annotation overlay on DISPLAY1.");
            using var graphics = Graphics.FromImage(image);
            nint source = GetDC(0);
            if (source == 0) throw new IOException("Cannot open the desktop DC for DISPLAY1.");
            try
            {
                nint target = graphics.GetHdc();
                try
                {
                    const int SrcCopy = 0x00CC0020, CaptureBlt = 0x40000000;
                    if (!BitBlt(target, 0, 0, area.Width, area.Height, source, area.Left, area.Top, SrcCopy | CaptureBlt))
                        throw new IOException("BitBlt failed for DISPLAY1.");
                }
                finally { graphics.ReleaseHdc(target); }
            }
            finally { ReleaseDC(0, source); }
        }
        finally { SetLiveSharing(wasIncluded); }
        CheckLiveDisplay();
        image.Save(file, ImageFormat.Png);
    }
}
