internal sealed class LatencyMonitor : ILatencyDisplay
{
    readonly PanelWindow panel = new();

    internal LatencyMonitor()
    {
        // Do not show a diagnostics window if it could end up in a shared screen.
        if (panel.CanExclude()) panel.Show();
        else panel.Dispose();
    }

    public void Render(WindowsLatency.Sample sample, bool failed, int dropped, string? pausedBy)
    {
        if (!panel.IsDisposed) panel.Render(sample, failed, dropped, pausedBy);
    }

    public void Dispose() => panel.Dispose();

    internal sealed class PanelWindow : TopmostForm
    {
        readonly Label values = new() { AutoSize = true, ForeColor = Color.White, UseMnemonic = false };
        protected override bool ShowWithoutActivation => true;

        internal PanelWindow()
        {
            Text = "OpenSkydive · 延迟监测";
            FormBorderStyle = FormBorderStyle.FixedToolWindow;
            ShowInTaskbar = false;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Padding = new Padding(14, 10, 14, 10);
            BackColor = Color.FromArgb(24, 32, 45);
            Font = new Font("Consolas", 10);
            values.Location = new Point(Padding.Left, Padding.Top);
            values.Text = "等待采样…";
            Controls.Add(values);
            StartPosition = FormStartPosition.Manual;
            var area = Screen.PrimaryScreen!.WorkingArea;
            Location = new Point(area.Left + 20, area.Top + 80);
        }

        internal bool CanExclude()
        {
            _ = Handle;
            return WindowCapturePolicy.Exclude(this);
        }

        internal void Render(WindowsLatency.Sample s, bool failed, int dropped, string? pausedBy = null)
        {
            static string Ms(double? n) => n is double x ? $"{x,6:0.0} ms" : "        —";
            string loss = s.LossPercent is double p ? $"{p:0.00}%  ({s.LostPackets} 个丢包)" : "—";
            string batch = s.SinceReadyMs is double age ? $"上次就绪 · {age / 1000:0.0} 秒前" : "尚无已就绪批次";
            if (s.SameCaptureBatches is int count && count > 1) batch += $" · 同一时间戳 ×{count}";
            values.Text = string.Join(Environment.NewLine,
                $"RTT      {Ms(s.RttMs)}   抖动      {Ms(s.JitterMs)}",
                $"丢包     {loss}   PLI/FIR {s.KeyframeRequests}",
                "",
                $"编码     {Ms(s.EncodeMs)}   采集→入队  {Ms(s.CaptureToSendMs)}",
                $"采集→管道 {Ms(s.CaptureToWriterMs)}   管道写入  {Ms(s.PipeWriteMs)}",
                $"帧数     {s.WrittenFrames} 已写入 · {s.RejectedFrames} 已拒绝 · 峰值 {s.PeakVideoQueue} · 丢弃 {s.SessionDropped}",
                $"视频报告 {s.ReportStatus}",
                $"文字确认 {Ms(s.InputAckMs)}   下一动作  {Ms(s.NextActionMs)}",
                $"帧龄     {Ms(s.FrameAgeMs)}   排队      {Ms(s.QueueMs)}",
                $"执行     {Ms(s.ExecuteMs)}   等待      {Ms(s.FrameWaitMs)}",
                "",
                batch,
                pausedBy ?? (s.WaitingMs is double pending ? $"等待下一动作 · {pending / 1000:0.0} s" : "最近事件 · 视频为 1 秒均值"),
                failed ? "日志不可用" : dropped > 0 ? $"已丢弃 {dropped} 条日志" : "本机日志 · OpenSkydive / Latency");
        }
    }
}
