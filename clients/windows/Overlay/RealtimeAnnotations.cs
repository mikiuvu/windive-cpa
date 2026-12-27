using System.Drawing;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

sealed partial class RealtimeAnnotations : IDisposable
{
    public sealed record CanvasItem(Guid Id, string Title, bool IsOpen, bool IsRetained);

    static readonly HashSet<string> Types =
    [
        "computer.annotations.clear", "computer.canvas.list", "computer.canvas", "computer.box", "computer.fill",
        "computer.rect", "computer.platter", "computer.line", "computer.circle", "computer.arc", "computer.polyline",
        "computer.label", "computer.ink"
    ];

    readonly Dictionary<long, RealtimeCanvas> canvases = [];
    readonly TimeProvider clock;
    readonly bool presentWindows;
    readonly long start;
    readonly InkCore ink = new();
    IntPtr core => ink.Handle;
    AnnotationSurface? desktop;
    AnnotationMap? desktopMap;
    bool sketching;
    (string Draft, Point DisplayOrigin, string Drawing)? growingBubble;

    public RealtimeAnnotations(bool presentWindows = true, TimeProvider? clock = null, IInkWindowSource? windows = null)
    {
        this.presentWindows = presentWindows;
        this.clock = clock ?? TimeProvider.System;
        start = this.clock.GetTimestamp();
        if (presentWindows && windows == null) AddWindows(ref windows);
        inkWindows = windows;
    }

    double Now => clock.GetElapsedTime(start).TotalSeconds;
    public Point DisplayOrigin { get; set; }

    public event Action? CanvasesChanged;

    public IReadOnlyList<CanvasItem> CanvasItems
    {
        get
        {
            if (core == IntPtr.Zero || Query(new JsonObject { ["op"] = "items" }) is not JsonArray items) return [];
            return items.Select(item => canvases.TryGetValue(item!["canvas"]!.GetValue<long>(), out var canvas)
                    ? new CanvasItem(canvas.Id, item["title"]!.GetValue<string>(), item["open"]!.GetValue<bool>(),
                        item["retained"]!.GetValue<bool>())
                    : null).OfType<CanvasItem>().ToArray();
        }
    }

    JsonObject Counts() => core == IntPtr.Zero ? new JsonObject() :
        Query(new JsonObject { ["op"] = "counts" }) as JsonObject ?? new JsonObject();

    public int RenderedMarkCount => Counts()["rendered"]?.GetValue<int>() ?? 0;
    public int DesktopMarkCount => Counts()["desktop"]?.GetValue<int>() ?? 0;
    public int MarkCount(string canvasId) => Counts()["canvases"]?[canvasId]?.GetValue<int>() ?? 0;

    internal AnnotationSurface? Desktop => desktop;
    internal Rectangle DesktopBounds => desktop == null ? Rectangle.Empty :
        new Rectangle(DisplayOrigin, Size.Ceiling(desktop.Map.Extent));

    internal RealtimeCanvas? FindCanvas(Guid id) => canvases.Values.FirstOrDefault(canvas => canvas.Id == id);

    /// The core's byte estimate of a canvas (retained-canvas budget).
    internal long Bytes(Guid id)
    {
        var key = FindCanvas(id)?.Key;
        return (Query(new JsonObject { ["op"] = "items" }) as JsonArray)?
            .FirstOrDefault(item => item!["canvas"]!.GetValue<long>() == key)?["bytes"]?.GetValue<long>() ?? 0;
    }

    partial void UpdateWindow(RealtimeCanvas canvas, bool show);
    partial void CloseWindow(RealtimeCanvas canvas);
    partial void UpdateOverlay();
    partial void Schedule();
    partial void AddPalette(JsonObject request);
    partial void DisposeWindows();
    partial void Restore();
    partial void Reshare();
    partial void WatchPointer();
    partial void ReadDensity(Rectangle display, ref double density);

    internal void Detach()
    {
        CanvasesChanged = null;
        foreach (var canvas in canvases.Values.Where(canvas => canvas.IsOpen).ToArray()) CloseCanvas(canvas.Id);
        if (presentWindows) DisposeWindows();
    }

    internal void RefreshSharing()
    {
        if (presentWindows && core != IntPtr.Zero) Reshare();
    }

    internal void Attach()
    {
        if (presentWindows && core != IntPtr.Zero) Restore();
    }

    void Canvas(Guid id, string op)
    {
        if (core != IntPtr.Zero && FindCanvas(id) is { } canvas)
            Call(new JsonObject { ["op"] = op, ["canvas"] = canvas.Key });
    }

    public void ShowCanvas(Guid id)
    {
        try { Canvas(id, "show"); }
        catch (IOException) { CloseCanvas(id); }
    }

    public void CloseCanvas(Guid id) => Canvas(id, "close");
    public void RemoveCanvas(Guid id) => Canvas(id, "remove");

    void Session(string op)
    {
        if (core != IntPtr.Zero) Call(new JsonObject { ["op"] = op });
    }

    public void Clear() => Session("clear");
    public void Pause() => Session("pause");
    public void CompleteTask() => Session("completeTask");
    public void Disconnect() => Session("disconnect");
    public void Reset() => Session("reset");

    internal void TrimRetained(long budget)
    {
        if (core != IntPtr.Zero) Call(new JsonObject { ["op"] = "trimRetained", ["budget"] = Math.Max(0, budget) });
    }

    internal bool Dismiss(PointF point, bool plain, double? age)
    {
        if (!presentWindows || core == IntPtr.Zero || DesktopMarkCount == 0) return false;
        var request = new JsonObject
        {
            ["op"] = "dismiss", ["point"] = new JsonArray((double)point.X + DisplayOrigin.X, (double)point.Y + DisplayOrigin.Y), ["plain"] = plain
        };
        if (age is { } seconds) request["captured"] = Now - seconds;
        var reply = Call(request);
        if (reply["failure"]?.GetValue<string>() is { } failure) throw new InvalidDataException(failure);
        return reply["dismissed"]!.GetValue<bool>();
    }

    public void ClearAll(bool session)
    {
        if (core != IntPtr.Zero) Call(new JsonObject { ["op"] = "clearAll", ["session"] = session });
    }

    public void Configure(double speed, double smoothing, IEnumerable<string> tools, bool session) => Query(new JsonObject
    {
        ["op"] = "configure", ["speed"] = speed, ["smoothing"] = smoothing, ["session"] = session,
        ["tools"] = new JsonArray(tools.Select(tool => (JsonNode?)tool).ToArray())
    });

    public string[] Feedback() => Feedback("feedback");
    public string[] TakeFeedback() => Feedback("takeFeedback");

    string[] Feedback(string op) => core == IntPtr.Zero ? [] :
        (Query(new JsonObject { ["op"] = op }) as JsonArray ?? []).Select(text => text!.GetValue<string>()).ToArray();

    internal bool Play(RealtimeCanvas? canvas = null) => (canvas?.Surface ?? desktop)?.Play(Now) == true;

    internal void PlaceDisplays(IEnumerable<(string Id, Rectangle Bounds)> displays)
    {
        if (core != IntPtr.Zero) Call(new JsonObject
        {
            ["op"] = "places",
            ["displays"] = new JsonArray(displays.Select(display => (JsonNode)new JsonArray(display.Id, Sides(display.Bounds))).ToArray())
        });
    }

    internal void DisplaysChanged(IEnumerable<Rectangle> displays)
    {
        if (core != IntPtr.Zero) Call(new JsonObject
        {
            ["op"] = "displays",
            ["rects"] = new JsonArray(displays.Select(display =>
                (JsonNode)new JsonArray(display.X, display.Y, display.Width, display.Height)).ToArray())
        });
    }

    public void Dispose()
    {
        if (core == IntPtr.Zero) return;
        CanvasesChanged = null;
        Reset();
        if (presentWindows) DisposeWindows();
        ink.Dispose();
    }

    static InvalidDataException Invalid() => new("Invalid annotation command");

    AnnotationSurface? Target(JsonNode? surface)
    {
        if (surface is JsonValue value && value.TryGetValue(out long key)) return canvases.GetValueOrDefault(key)?.Surface;
        if (desktop == null && desktopMap is { } map) desktop = new AnnotationSurface(map, ink);
        return desktop;
    }

    /// The closed effect set of core/src/annotations/api.rs (`effectKinds`).
    internal const int EffectVersion = 5;
    internal static readonly string[] EffectKinds =
        ["draw", "clear", "interrupt", "selection", "copy", "open", "show", "close", "discard", "display", "forget", "rehome", "regions", "move"];

    internal void Apply(JsonObject reply, string? autoBubble = null, bool continuing = false)
    {
        bool overlay = false;
        var effects = new Queue<JsonNode?>(reply["effects"]?.AsArray() ?? []);
        while (effects.TryDequeue(out var node))
        {
            var effect = node!.AsObject();
            long key = effect["canvas"]?.GetValue<long>() ?? 0;
            var target = effect["surface"];
            long? surfaceKey = target is JsonValue v && v.TryGetValue(out long k) ? k : null;
            switch (effect["op"]?.GetValue<string>())
            {
                case "draw":
                    if (Target(target) is not { } surface) break;
                    var removed = effect["remove"]?.AsArray().Select(item => item!.GetValue<long>()).ToHashSet() ?? [];
                    bool inherited = continuing && surface.Marks.Any(mark => mark.AutoBubble && removed.Contains(mark.Key));
                    if (removed.Count > 0) surface.Marks.RemoveAll(mark => removed.Contains(mark.Key));
                    if (effect["add"] is JsonObject add)
                    {
                        int place = effect["before"] is JsonValue before ? surface.Marks.FindIndex(mark => mark.Key == before.GetValue<long>()) : -1;
                        var added = Build(add, surface.Copies);
                        if (inherited || autoBubble != null && added.Id == autoBubble) added = added with { AutoBubble = true };
                        surface.Add(added, place);
                    }
                    surface.Follow(effect["follow"]?.AsArray().Select(pair => (pair![0]!.GetValue<long>(), pair[1]!.GetValue<long>())) ?? []);
                    Redraw(surfaceKey, ref overlay);
                    break;
                case "clear":
                    growingBubble = null;
                    desktop?.Clear();
                    desktop = null;
                    desktopDisplay = null;
                    overlay = true;
                    break;
                case "interrupt":
                    Target(target)?.Interrupt(effect["remove"]!.AsArray().Select(item => item!.GetValue<long>()).ToHashSet(),
                        effect["stop"]!.AsArray().ToDictionary(item => item![0]!.GetValue<long>(), item => item![1]!.GetValue<double>()));
                    Redraw(surfaceKey, ref overlay);
                    break;
                case "selection":
                    if (Target(target) is not { } selected) break;
                    selected.Selection = effect["points"]!.AsArray().Select(CorePoint).ToArray();
                    Redraw(surfaceKey, ref overlay);
                    break;
                case "copy":
                    if (Target(target) is not { } copied) break;
                    var rect = CoreRect(effect["rect"]);
                    long? keep = effect["keep"]?.GetValue<long>();
                    copied.Copies = [.. copied.Copies.Where(copy => copy.Key == keep), new InkSnapshot(effect["copy"]!.GetValue<long>(),
                        Rectangle.Round(rect), effect["clip"]!.AsArray().Select(CorePoint).ToArray(), copied.InkLayers())];
                    break;
                case "open":
                    var frame = effect["frame"]!.AsArray();
                    var bounds = CoreRect(effect["rect"]);
                    var canvas = new RealtimeCanvas(key, effect["id"]!.GetValue<string>(),
                        new AnnotationMap(new Size(frame[0]!.GetValue<int>(), frame[1]!.GetValue<int>()), bounds.Size), ink)
                    {
                        Title = effect["title"]!.GetValue<string>(), Bounds = bounds, IsOpen = true
                    };
                    canvases[key] = canvas;
                    if (presentWindows) UpdateWindow(canvas, true);
                    break;
                case "show":
                    if (!canvases.TryGetValue(key, out var shown)) break;
                    if (effect["moved"]?.GetValue<bool>() == true) shown.SavedFrame = null;
                    shown.Title = effect["title"]!.GetValue<string>();
                    shown.Bounds = CoreRect(effect["rect"]);
                    shown.IsOpen = true;
                    if (presentWindows) UpdateWindow(shown, true);
                    break;
                case "close":
                    if (!canvases.TryGetValue(key, out var closed)) break;
                    closed.IsOpen = false;
                    if (presentWindows) CloseWindow(closed);
                    break;
                case "discard":
                    if (!canvases.Remove(key, out var discarded)) break;
                    discarded.IsOpen = false;
                    if (presentWindows) CloseWindow(discarded);
                    discarded.Surface.Clear();
                    break;
                case "display":
                    growingBubble = null;
                    ShowDisplay(Rectangle.Round(CoreRect(effect["rect"])));
                    overlay = true;
                    break;
                case "forget":
                    ForgetDisplay(Rectangle.Round(CoreRect(effect["rect"])));
                    break;
                case "rehome":
                    Rehome(effect["moves"]!.AsArray().ToDictionary(pair => Rectangle.Round(CoreRect(pair![0])),
                        pair => Rectangle.Round(CoreRect(pair![1]))));
                    overlay = true;
                    break;
                case "regions":
                    if (desktop == null) break;
                    desktop.Settled = effect["settled"]!.GetValue<long>();
                    desktop.Regions = effect["regions"]!.AsArray().Select(region => Region(region!)).ToArray();
                    desktop.Place();
                    overlay = true;
                    var unmeasured = effect["measure"]!.AsArray().Select(item => item!.GetValue<long>()).ToHashSet();
                    if (unmeasured.Count == 0) break;
                    MeasureNotes(desktop, desktop.Marks.Where(mark => unmeasured.Contains(mark.Key)));
                    foreach (var regrouped in Query(new JsonObject { ["op"] = "regions" })!["effects"]!.AsArray()) effects.Enqueue(regrouped);
                    break;
                case "move":
                    if (Target(target) is not { } displaced) break;
                    displaced.Displace(effect["marks"]!.AsArray().Select(item => item!.GetValue<long>()).ToHashSet(),
                        CorePoint(effect["by"]), effect["front"]!.GetValue<bool>());
                    Redraw(surfaceKey, ref overlay);
                    break;
                default: throw new InvalidDataException($"Unknown annotation effect {effect["op"]}");
            }
        }
        if (presentWindows)
        {
            if (overlay && !following) UpdateOverlay();
            Schedule();
        }
        if (inkWindows != null && !following) ScheduleFollow(ink.Wait(Now, false));
        if (reply["changed"]?.GetValue<bool>() == true) CanvasesChanged?.Invoke();
    }

    void Redraw(long? surface, ref bool overlay)
    {
        if (surface == null) overlay = true;
        else if (presentWindows && canvases.TryGetValue(surface.Value, out var canvas) && canvas.IsOpen)
            UpdateWindow(canvas, false);
    }

    // Called after Aim selects the display. Ink IDs are local to that surface, even when it moves.
    (string Id, bool Occupied)? PrepareBubble(JsonObject fields, Size frame, Size screen)
    {
        // text1 accepts exactly one new vertex. Zero vertices continue the last label.
        if (fields["canvas_id"] != null || fields["tool"]?.ToString() != "text1" || fields["drawing_id"] != null ||
            fields["points"] is not JsonArray { Count: 1 } points) return null;

        // Rust accepts unsigned decimal strings for absolute anchors. Leave relative pen steps alone.
        string[]? pair = points[0] switch
        {
            JsonValue value when value.TryGetValue<string>(out var at) => at.Split(',', StringSplitOptions.TrimEntries),
            JsonArray { Count: 2 } xy when xy.All(v => v?.GetValueKind() == JsonValueKind.Number) =>
                [xy[0]!.ToJsonString(), xy[1]!.ToJsonString()],
            _ => null
        };
        var style = points[0] is JsonArray ? NumberStyles.Float : NumberStyles.AllowDecimalPoint;
        if (pair is not [var left, var top] ||
            !double.TryParse(left, style, CultureInfo.InvariantCulture, out double x) ||
            !double.TryParse(top, style, CultureInfo.InvariantCulture, out double y) ||
            !double.IsFinite(x) || !double.IsFinite(y) || x < 0 || x >= frame.Width || y < 0 || y >= frame.Height) return null;
        points[0] = points[0] is JsonArray
            ? FormattableString.Invariant($"{Math.Abs(x):0.#################},{Math.Abs(y):0.#################}")
            : $"{left},{top}";
        int px = (int)Math.Round(x * ((double)screen.Width / frame.Width), MidpointRounding.AwayFromZero);
        int py = (int)Math.Round(y * ((double)screen.Height / frame.Height), MidpointRounding.AwayFromZero);
        string anchor = FormattableString.Invariant($"__windive_auto_text1:{px},{py}");
        // Ownership travels with the mark, never with a prefix or a vacant slot in the family.
        string prefix = anchor + ":";
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var mark in desktop?.Marks ?? [])
        {
            if (mark.Id is not { } name || (name != anchor && !name.StartsWith(prefix, StringComparison.Ordinal))) continue;
            if (mark.AutoBubble && mark.Shift.IsEmpty)
            {
                fields["drawing_id"] = name;
                return (name, true);
            }
            used.Add(name);
        }
        string id = anchor;
        for (int suffix = 1; used.Contains(id); suffix++) id = FormattableString.Invariant($"{anchor}:{suffix}");
        fields["drawing_id"] = id;
        return (id, false);
    }

    public bool TryPerform(JsonElement command, Size frame, Size screen, out object? output, out string? code,
        string? id = null)
    {
        ObjectDisposedException.ThrowIf(core == IntPtr.Zero, this);
        output = null;
        code = null;
        var type = command.ValueKind == JsonValueKind.Object && command.TryGetProperty("type", out var value) &&
            value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        if (type == null || !Types.Contains(type)) return false;
        var fields = JsonNode.Parse(command.GetRawText())!.AsObject();
        bool onDesktop = fields["canvas_id"] == null && type is not
            ("computer.annotations.clear" or "computer.canvas.list" or "computer.canvas");
        var display = new Rectangle(DisplayOrigin, screen);
        if (onDesktop) Aim(display, frame, screen, type == "computer.ink");
        var growing = growingBubble;
        string? autoId = null;
        if (type == "computer.ink")
        {
            growingBubble = null;
            if (onDesktop) autoId = PrepareBubble(fields, frame, screen)?.Id;
            if (growing is { } prior && prior.Draft == id && autoId != null && autoId != prior.Drawing)
                Call(new JsonObject { ["op"] = "preview", ["draft"] = null });
        }
        var action = new JsonObject { ["type"] = type, ["fields"] = fields };
        if (id != null) action["id"] = id;
        var reply = Call(Placed(new JsonObject { ["op"] = "perform", ["command"] = action }, display, frame), autoId);
        switch (reply["refused"]?.GetValue<string>())
        {
            case "tooManyCanvases":
                code = "too_many_canvases";
                return true;
            case not null: throw Invalid();
        }
        if (reply["handled"]?.GetValue<bool>() != true) return false;
        // Command previews omit explicit IDs. Draft::name assigns the final ID without another draw effect.
        if (type == "computer.ink" && onDesktop && autoId == null && growing is { } bubble && bubble.Draft == id &&
            bubble.DisplayOrigin == DisplayOrigin && fields["drawing_id"]?.ToString() is { } name && desktop?.Marks is { } marks)
        {
            int index = marks.FindLastIndex(mark => mark.Id == bubble.Drawing);
            if (index >= 0) marks[index] = marks[index] with { Id = name, AutoBubble = false };
        }
        output = reply["output"]?.DeepClone();
        return true;
    }

    internal void Sketch(JsonObject? draft, Size frame, Size screen)
    {
        if (core == IntPtr.Zero || draft == null && !sketching) return;
        sketching = draft != null;
        var request = new JsonObject { ["op"] = "preview", ["draft"] = draft?.DeepClone() };
        var draftId = draft?["id"]?.ToString();
        if (draftId != growingBubble?.Draft || growingBubble?.DisplayOrigin != DisplayOrigin) growingBubble = null;
        string? autoId = null;
        if (request["draft"]?["fields"] is JsonObject fields)
        {
            var display = new Rectangle(DisplayOrigin, screen);
            Aim(display, frame, screen, inking: true);
            // Preview paints permanently, even on cancellation. Only grow a new bubble here.
            // Keep an existing bubble intact until perform can replace it and relink its followers.
            if (draftId != null && PrepareBubble(fields, frame, screen) is { } bubble)
            {
                if (growingBubble is { } prior && prior.Drawing != bubble.Id)
                {
                    Call(new JsonObject { ["op"] = "preview", ["draft"] = null });
                    growingBubble = null;
                }
                if (bubble.Occupied && growingBubble?.Drawing != bubble.Id) request["draft"]!["fields"] = null;
                else
                {
                    growingBubble = (draftId, DisplayOrigin, bubble.Id);
                    autoId = bubble.Id;
                }
            }
            Placed(request, display, frame);
        }
        Call(request, autoId);
    }

    void Aim(Rectangle display, Size frame, Size screen, bool inking)
    {
        var map = new AnnotationMap(frame, screen);
        ShowInk(display);
        if (inking) Follow(starting: true);
        desktopMap = map;
        desktopDisplay = display;
    }

    JsonObject Placed(JsonObject request, Rectangle display, Size frame)
    {
        double density = 1;
        if (presentWindows) ReadDensity(display, ref density);
        request["frame"] = new JsonObject
        {
            ["width"] = frame.Width, ["height"] = frame.Height, ["bounds"] = Sides(display), ["density"] = density,
        };
        if (presentWindows) AddPalette(request);
        return request;
    }
}
