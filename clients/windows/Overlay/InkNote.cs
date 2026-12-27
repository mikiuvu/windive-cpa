using System.Drawing;
using System.Runtime.InteropServices;

[StructLayout(LayoutKind.Sequential)]
struct InkScript
{
    public double Size, Ascent, Descent, Line, X, Y, Width, Height;
    [MarshalAs(UnmanagedType.U1)]
    public bool Platter;
}

[StructLayout(LayoutKind.Sequential)]
struct InkRow
{
    public double X, Baseline, Width, Trailing;
    [MarshalAs(UnmanagedType.U1)]
    public bool Rtl;
}

[StructLayout(LayoutKind.Sequential)]
struct InkLayout
{
    public InkRect Body;
    public double Corner, X, Y;
    [MarshalAs(UnmanagedType.U1)]
    public bool Multiline, Rtl, Emerging, Widened;
}

[StructLayout(LayoutKind.Sequential)]
struct InkShadow
{
    public double Offset, Blur, Opacity, Margin;
}

interface IInkFont : IDisposable
{
    double Ascent { get; }
    double Descent { get; }
    int Fit(string text, double width);
    double Width(string text, bool rtl);
}

sealed partial class InkNote
{
    static partial void Open(float size, ref IInkFont? font);

    readonly NoteLine[] lines;
    readonly InkRow[] rows;

    public InkScript Script { get; }
    public InkLayout? Whole { get; }
    public InkNote? Original { get; private init; }
    public int Rows => rows.Length;

    InkNote(AnnotationMark mark, PointF anchor, SizeF canvas, IInkFont font)
    {
        var script = new InkScript
        {
            Size = mark.Width, Ascent = font.Ascent, Descent = font.Descent, Line = mark.Width * mark.LineHeight,
            X = anchor.X, Y = anchor.Y, Width = canvas.Width, Height = canvas.Height, Platter = mark.Fill != null
        };
        Script = script;
        double wrap = InkCore.Wrap(script);
        var text = mark.Text!;
        var wrapped = AnnotationMark.Wrap(text, rest => font.Fit(rest, wrap));
        var placed = new InkRow[wrapped.Length];
        for (int index = 0; index < placed.Length; index++)
        {
            var (start, line) = wrapped[index];
            int first = start == 0 ? 0 : text.LastIndexOf('\n', start - 1) + 1, end = text.IndexOf('\n', start);
            bool rtl = InkCore.Rtl(text[first..(end < 0 ? text.Length : end)]);
            double width = font.Width(line, rtl);
            placed[index] = new InkRow
            {
                Baseline = script.Y + script.Ascent + index * script.Line, Width = width,
                Trailing = Math.Max(0, width - font.Width(line.TrimEnd(), rtl)), Rtl = rtl
            };
        }
        int fitting = InkCore.Place(script, placed);
        lines = wrapped[..fitting];
        rows = placed[..fitting];
        Whole = InkCore.Layout(script, rows, rows.Length, 0, 0);
    }

    public static InkNote? Of(AnnotationMark mark, PointF anchor, SizeF canvas, InkNote? original = null)
    {
        if (mark.WrapWidth <= 0) return null;
        var known = original == null ? mark.Note?.Original ?? mark.Note : mark.Note;
        if (known != null && known.Script.X == anchor.X && known.Script.Y == anchor.Y &&
            known.Script.Width == canvas.Width && known.Script.Height == canvas.Height) return known;
        IInkFont? font = null;
        Open(mark.Width, ref font);
        if (font == null) return null;
        using (font) return new InkNote(mark, anchor, canvas, font) { Original = original };
    }

    public InkLayout? Written(int characters, double previous)
    {
        if (lines.Length == 0 || characters >= lines[^1].Start + lines[^1].Text.Length) return Whole;
        int index = Math.Max(0, Array.FindLastIndex(lines, line => line.Start < characters));
        int shown = Math.Clamp(characters - lines[index].Start, 0, lines[index].Text.Length);
        double written = rows[index].Width;
        if (shown == 0) written = 0;
        else if (shown < lines[index].Text.Length)
        {
            IInkFont? font = null;
            Open((float)Script.Size, ref font);
            using (font) written = font!.Width(AnnotationMark.Prefix(lines[index].Text, shown), rows[index].Rtl);
        }
        return InkCore.Layout(Script, rows, index, written, previous);
    }

    public RectangleF? Frame
    {
        get
        {
            if (Whole is not { } whole) return null;
            float margin = Script.Platter ? (float)InkCore.Shadow(Script.Size).Margin : 0;
            return RectangleF.Inflate(whole.Body.Rectangle, margin, margin);
        }
    }

    public float? Bottom => Whole is { } whole
        ? (float)(whole.Body.Y + whole.Body.Height + Math.Max(0, Script.Y - whole.Body.Y)) : null;
}

sealed class NoteLayout(IReadOnlyList<AnnotationMark> marks, SizeF canvas, AnnotationSurface? surface = null)
{
    readonly Dictionary<long, InkNote?> placed = [];
    readonly List<RectangleF> bodies = [];
    int next;

    public NoteLayout(AnnotationSurface surface) : this(surface.Marks, surface.Map.Extent, surface) { }

    public PointF Anchor(AnnotationMark mark)
    {
        return Note(mark) is { } note ? new PointF((float)note.Script.X, (float)note.Script.Y) : mark.Points[0];
    }

    public InkNote? Note(AnnotationMark mark)
    {
        if (mark.WrapWidth <= 0) return null;
        // The cursor and region renderer can ask for the last label first.
        while (!placed.ContainsKey(mark.Key) && next < marks.Count)
        {
            var earlier = marks[next++];
            if (earlier.WrapWidth > 0) Place(earlier);
        }
        return Place(mark);
    }

    InkNote? Place(AnnotationMark mark)
    {
        // A replacement can be later than its followers. Reserve its key before following After.
        if (!placed.TryAdd(mark.Key, null)) return placed[mark.Key];
        var anchor = mark.Points[0];
        if (mark.After is long above && marks.FirstOrDefault(item => item.Key == above) is { } parent &&
            Place(parent)?.Bottom is float bottom)
            anchor.Y = Math.Max(anchor.Y, bottom + (surface?.Shift(above) ?? 0) - (surface?.Shift(mark.Key) ?? 0));

        var note = InkNote.Of(mark, anchor, canvas);
        if (surface is { IsDesktop: true } && mark.Fill != null && !mark.Erase && note?.Whole != null)
        {
            if (mark.Key <= surface.Settled)
            {
                // Keep the layout baked into a region until its After anchor is remeasured.
                if (mark.Note?.Original == note) note = mark.Note;
                RememberRegion(mark.Key, note.Whole!.Value.Body.Rectangle);
            }
            else
            {
                if (mark.Shift.IsEmpty) note = Avoid(mark, anchor, note);
                bodies.Add(note.Whole!.Value.Body.Rectangle);
            }
        }
        return placed[mark.Key] = mark.Note = note;
    }

    void RememberRegion(long key, RectangleF body)
    {
        foreach (var region in surface!.Regions)
        foreach (var member in region.Members)
        {
            if (member.Key != key || region.Hidden) continue;
            var rect = body;
            rect.Offset(member.X, member.Y);
            if (member.Cuts.Any(cut => cut.Contains(rect))) continue;
            rect.Offset(region.Offset);
            bodies.Add(rect);
        }
    }

    public InkSprite? Platter(AnnotationMark mark) => mark.Drawn == null ? null : surface?.Cursor.Platter(mark.Key);

    InkNote Avoid(AnnotationMark mark, PointF anchor, InkNote original)
    {
        float gap = Math.Max(8, mark.Width * 0.25f);
        InkNote? TryStack(bool down)
        {
            var point = anchor;
            var body = original.Whole!.Value.Body.Rectangle;
            // Each obstacle can require a move and a recheck after measuring the new rows.
            for (int attempt = 0; attempt <= 2 * bodies.Count; attempt++)
            {
                var clearance = RectangleF.Inflate(body, 0, gap);
                float dy = 0;
                foreach (var other in bodies)
                    if (clearance.IntersectsWith(other))
                        dy = down ? Math.Max(dy, MathF.Ceiling(other.Bottom + gap - body.Top))
                                  : Math.Min(dy, MathF.Floor(other.Top - gap - body.Bottom));
                if (dy == 0)
                {
                    if (point == anchor) return original;
                    // Measure only at a free slot. Moving up may reveal previously clipped rows.
                    if (InkNote.Of(mark, point, canvas, original) is not { Whole: { } layout } moved ||
                        moved.Rows < original.Rows) return null;
                    var actual = layout.Body.Rectangle;
                    if (actual == body) return moved;
                    if (actual.Top < 4 || actual.Bottom > canvas.Height - 4) return null;
                    body = actual;
                    continue;
                }
                if (down ? body.Bottom + dy > canvas.Height - 4 : body.Top + dy < 4) return null;
                point.Y += dy;
                body.Offset(0, dy);
            }
            return null;
        }
        return TryStack(true) ?? TryStack(false) ?? original;
    }
}

sealed partial class InkCore
{
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    [DllImport("SkydiveCore", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.U1)]
    static extern bool skydive_ink_rtl(string units, uint count);

    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    [DllImport("SkydiveCore", CallingConvention = CallingConvention.Cdecl)]
    static extern InkShadow skydive_ink_shadow(double size);

    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    [DllImport("SkydiveCore", CallingConvention = CallingConvention.Cdecl)]
    static extern double skydive_ink_wrap(in InkScript text);

    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    [DllImport("SkydiveCore", CallingConvention = CallingConvention.Cdecl)]
    static extern uint skydive_ink_rows(in InkScript text, [In, Out] InkRow[] rows, uint count);

    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    [DllImport("SkydiveCore", CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.U1)]
    static extern bool skydive_ink_layout(in InkScript text, [In] InkRow[] rows, uint count, uint row, double written,
        double previous, out InkLayout layout);

    public static bool Rtl(string text) => skydive_ink_rtl(text, (uint)text.Length);
    public static InkShadow Shadow(double size) => skydive_ink_shadow(size);
    public static double Wrap(in InkScript script) => skydive_ink_wrap(script);
    public static int Place(in InkScript script, InkRow[] rows) => (int)skydive_ink_rows(script, rows, (uint)rows.Length);

    public static InkLayout? Layout(in InkScript script, InkRow[] rows, int row, double written, double previous) =>
        skydive_ink_layout(script, rows, (uint)rows.Length, (uint)row, written, previous, out var layout) ? layout : null;
}
