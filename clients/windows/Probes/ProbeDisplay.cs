/// Probe coordinates use the same per-monitor DPI context as the windows being tested.
static class ProbeDisplay
{
    internal static Screen? Active { get; private set; }

    internal static Screen Target()
    {
        var target = Screen.AllScreens.FirstOrDefault(s => !s.Primary &&
            string.Equals(s.DeviceName, @"\\.\DISPLAY1", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("Probes require DISPLAY1 as a secondary monitor.");
        if (Active != null)
        {
            if (target.Bounds != Active.Bounds) throw new InvalidOperationException("Probe display changed.");
            return target;
        }
        Active = target;
        Console.WriteLine($"INFO probe display {Active.DeviceName} primary={Active.Primary} bounds={Active.Bounds} work={Active.WorkingArea}");
        return Active;
    }

    internal static void Position(Form form)
    {
        var area = Target().WorkingArea;
        form.StartPosition = FormStartPosition.Manual;
        form.ShowInTaskbar = false;
        form.Location = area.Location + new Size(Math.Max(0, (area.Width - form.Width) / 2), Math.Max(0, (area.Height - form.Height) / 2));
    }

    internal static void Show(Form form)
    {
        Position(form);
        _ = form.Handle;
        Position(form);
        Check(form);
        form.Show();
        Check(form);
    }

    internal static void Check(Form form)
    {
        if (!Target().Bounds.Contains(form.Bounds))
            throw new InvalidDataException($"{form.GetType().Name} outside probe display: {form.Bounds}");
    }
}
