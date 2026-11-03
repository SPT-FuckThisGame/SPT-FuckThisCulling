using System;
using System.Globalization;
using UnityEngine;

namespace FuckThisCulling.Overlay;

/// <summary>
/// The overlay's IMGUI panel. Repaint only: four cached graph textures and cached labels. No controls,
/// GUILayout traversal, mouse handling, scene queries or per-repaint history work.
/// </summary>
/// <remarks>
/// <see cref="Refresh"/> rebuilds the cached text and graph pixels at the controller's cadence; <see cref="Draw"/> only paints them. The panel owns its four graph
/// textures (<c>HideAndDontSave</c>) and destroys them in <see cref="Dispose"/>. Main-thread only.
/// </remarks>
internal sealed class OverlayPanel : IDisposable
{
    /// <summary>Panel width in panel pixels; the controller scales the GUI matrix by the placed width divided by this.</summary>
    internal const int Width = 500;

    /// <summary>Panel height in panel pixels without the warning strip.</summary>
    internal const int NormalHeight = 366;
    private const int PlotWidth = 468;
    private const int PlotHeight = 36;

    private static readonly Color Ink = new(.035f, .05f, .075f, .96f);
    private static readonly Color White = new(.91f, .95f, 1);
    private static readonly Color Muted = new(.61f, .69f, .79f);
    private static readonly Color32 FrameColor = new(151, 197, 255, 255);
    private static readonly Color32 CpuColor = new(255, 201, 103, 255);
    private static readonly Color32 HideColor = new(81, 211, 205, 255);
    private static readonly Color32 RevealColor = new(255, 147, 116, 255);
    private static readonly Color32 WriteColor = new(211, 216, 236, 255);

    private readonly Texture2D[] _plots = new Texture2D[4];
    private readonly Color32[] _pixels = new Color32[PlotWidth * PlotHeight];
    private readonly string _caption = "Hi-Z Culling " + typeof(Plugin).Assembly.GetName().Version.ToString(3);
    private GUIStyle _title;
    private GUIStyle _left;
    private GUIStyle _right;
    private GUIStyle _small;
    private GUIStyle _smallRight;
    private string _mode = "";
    private string _policy = "";
    private string _frame = "Collecting...";
    private string _cpu = "Collecting...";
    private string _writes = "-- writes";
    private string _hides = "-- hide";
    private string _reveals = "-- reveal";
    private string _hidden = "No Hi-Z registry";
    private string _health = "";
    private string _footer = "";
    private string _warning = "";
    private string _frameScale = "";
    private string _cpuScale = "";
    private string _changeScale = "";

    #region Placement

    /// <summary>Current panel height in panel pixels: <see cref="NormalHeight"/>, plus the 24 px warning strip while a warning is shown.</summary>
    internal int Height => NormalHeight + (_warning.Length > 0 ? 24 : 0);

    /// <summary>
    /// Places the panel in a screen corner with a 12 px margin. The scale is the screen height relative to 1080 (clamped to 0.75-2) times the user setting
    /// (clamped to 0.65-1.75), reduced so the panel always fits the screen with a 12 px margin on each side.
    /// </summary>
    /// <param name="screenWidth">Screen width in pixels.</param>
    /// <param name="screenHeight">Screen height in pixels.</param>
    /// <param name="setting">The user's overlay scale setting.</param>
    /// <param name="corner">The anchor corner.</param>
    /// <param name="height">The panel height in panel pixels (<see cref="Height"/>).</param>
    /// <returns>The panel rectangle in screen pixels, top-left origin.</returns>
    internal static Rect Placement(int screenWidth, int screenHeight, float setting, OverlayCorner corner, int height)
    {
        float scale = Mathf.Clamp(screenHeight / 1080f, .75f, 2f) * Mathf.Clamp(setting, .65f, 1.75f);
        scale = Mathf.Min(scale, Mathf.Max(.1f, (screenWidth - 24f) / Width), Mathf.Max(.1f, (screenHeight - 24f) / height));
        float w = Width * scale;
        float h = height * scale;
        bool right = corner is OverlayCorner.TopRight or OverlayCorner.BottomRight;
        bool bottom = corner is OverlayCorner.BottomLeft or OverlayCorner.BottomRight;
        return new Rect(right ? screenWidth - 12 - w : 12, bottom ? screenHeight - 12 - h : 12, w, h);
    }

    #endregion

    #region Refresh and graphs

    private static string N(double value, string format = "0.00") => value.ToString(format, CultureInfo.InvariantCulture);

    private static string Count(int n) => n >= 1000000 ? N(n / 1000000.0, "0.0") + "m" : n >= 1000 ? N(n / 1000.0, "0.0") + "k" : n.ToString(CultureInfo.InvariantCulture);

    private static float Scale(float maximum, float minimum)
    {
        float target = Mathf.Max(minimum, maximum * 1.12f);
        float power = Mathf.Pow(10, Mathf.Floor(Mathf.Log10(target)));
        float v = target / power;
        return (v <= 1 ? 1 : v <= 2 ? 2 : v <= 5 ? 5 : 10) * power;
    }

    /// <summary>
    /// Rebuilds the cached labels and the four graph textures from the history: 5 s statistics, 30 s graphs. Readback errors seen in the history replace the warning text.
    /// </summary>
    /// <param name="history">The fixed-storage sample history.</param>
    /// <param name="now">Realtime-since-startup seconds, as passed to the history.</param>
    /// <param name="modeText">The mode label.</param>
    /// <param name="policyText">The detector and shadow policy line.</param>
    /// <param name="warningText">The warning strip text; null or empty hides the strip.</param>
    /// <param name="frozen">The engine's visibility is frozen; the health line says so instead of showing result age.</param>
    internal void Refresh(OverlayHistory history, double now, string modeText, string policyText, string warningText, bool frozen)
    {
        _mode = modeText;
        _policy = policyText;
        _warning = warningText ?? "";
        var s = history.Summarize(now, 5);
        bool ready = s.Frames > 0;
        _frame = ready
            ? N(s.FrameMs, "0.0") + " ms avg   " + (s.FrameMs > 0 ? N(1000 / s.FrameMs, "0") : "--") + " FPS   " + N(s.FramePeak, "0.0") + " peak"
            : "Collecting frame history...";
        _cpu = ready ? N(s.CpuMs, "0.000") + " ms avg   " + N(s.CpuPeak, "0.000") + " peak" : "Collecting cost history...";
        _writes = ready ? N(s.Writes, "0") + " writes" : "-- writes";
        _hides = ready ? N(s.Hides, "0") + " hide" : "-- hide";
        _reveals = ready ? N(s.Reveals, "0") + " reveal" : "-- reveal";
        _hidden = s.Active && s.Eligible > 0
            ? Count(s.Hidden) + " / " + Count(s.Eligible) + "   " + N(100.0 * s.Hidden / s.Eligible, "0.0") + "%"
                + (s.PcHidden > 0 ? "  (PC " + Count(s.PcHidden) + ")" : "")
            : "No Hi-Z registry";
        string gpu = !s.Active ? "Hi-Z inactive" : !s.GpuEnabled ? "GPU timing off" : s.GpuSamples == 0 ? "GPU timing waiting" : "GPU " + N(s.GpuPerQuery, "0.000") + " ms/query";
        _health = frozen
            ? gpu + "   |   Frozen visibility; queries stopped"
            : gpu + (s.HasAge ? "   |   Age " + N(s.Age, "0.0") + "f" : "   |   Awaiting results")
                + "   Pose-held " + N(s.HeldPercent, "0") + "%   Busy " + N(s.BusyPercent, "0") + "%";
        if (s.Errors > 0)
            _warning = "Readback errors in history: " + s.Errors;
        _footer = "5 s stats   |   30 s graphs   |   250 ms bins   |   Counts, not draw calls";
        float maxFrame = 0;
        float maxCpu = 0;
        float maxChanges = 0;
        for (int i = 0; i < history.Count; i++)
        {
            var b = history.Get(i);
            if (b.Frames == 0 || b.End <= now - OverlayHistory.Window)
                continue;
            maxFrame = Mathf.Max(maxFrame, (float)(b.FrameMs / b.Frames));
            maxCpu = Mathf.Max(maxCpu, (float)(b.CpuMs / b.Frames));
            maxChanges = Mathf.Max(maxChanges, (float)(b.Writes / (b.End - b.Start)));
        }
        float fy = Scale(maxFrame, 16);
        float cy = Scale(maxCpu, .25f);
        float wy = Scale(maxChanges, 10);
        _frameScale = "0–" + N(fy, "0.#") + " ms";
        _cpuScale = "0–" + N(cy, "0.##") + " ms";
        _changeScale = "0–" + N(wy, "0") + " /s";
        Plot(history, now, 0, fy);
        Plot(history, now, 1, cy);
        Plot(history, now, 2, wy);
        Plot(history, now, 3, 100);
    }

    private void Pixel(int x, int y, Color32 color)
    {
        if ((uint)x < PlotWidth && (uint)y < PlotHeight)
            _pixels[y * PlotWidth + x] = color;
    }

    private void Line(int x0, int y0, int x1, int y1, Color32 color)
    {
        if (x1 < 0 || x0 >= PlotWidth)
            return;
        int dx = Math.Abs(x1 - x0);
        int sx = x0 < x1 ? 1 : -1;
        int dy = -Math.Abs(y1 - y0);
        int sy = y0 < y1 ? 1 : -1;
        int error = dx + dy;
        while (true)
        {
            Pixel(x0, y0, color);
            Pixel(x0, y0 + 1, color);
            if (x0 == x1 && y0 == y1)
                break;
            int twice = 2 * error;
            if (twice >= dy)
            {
                error += dy;
                x0 += sx;
            }

            if (twice <= dx)
            {
                error += dx;
                y0 += sy;
            }
        }
    }

    private static double Value(OverlayHistory.Bin b, int kind, int series)
    {
        if (kind == 0)
            return b.FrameMs / b.Frames;
        if (kind == 1)
            return b.CpuMs / b.Frames;
        if (kind == 3)
            return b.HiddenPercent / b.Frames;
        return (series == 0 ? b.Writes : series == 1 ? b.Hides : b.Reveals) / (b.End - b.Start);
    }

    private void Plot(OverlayHistory history, double now, int kind, float ymax)
    {
        var bg = new Color32(12, 20, 30, 255);
        for (int i = 0; i < _pixels.Length; i++)
            _pixels[i] = bg;
        var grid = new Color32(40, 53, 69, 255);
        for (int y = 0; y < PlotHeight; y += PlotHeight / 2)
        {
            for (int x = 0; x < PlotWidth; x++)
                Pixel(x, y, grid);
        }

        for (int x = 0; x < PlotWidth; x += PlotWidth / 3)
        {
            for (int y = 0; y < PlotHeight; y++)
                Pixel(x, y, grid);
        }

        int seriesCount = kind == 2 ? 3 : 1;
        for (int series = 0; series < seriesCount; series++)
        {
            bool prior = false;
            int px = 0;
            int py = 0;
            var color = kind == 0 ? FrameColor : kind == 1 ? CpuColor : kind == 3 ? HideColor : series == 0 ? WriteColor : series == 1 ? HideColor : RevealColor;
            for (int i = 0; i < history.Count; i++)
            {
                var b = history.Get(i);
                if (b.End <= now - OverlayHistory.Window || b.Frames == 0 || kind == 3 && !b.Active)
                {
                    prior = false;
                    continue;
                }

                int x = Mathf.RoundToInt((float)((b.End - (now - OverlayHistory.Window)) / OverlayHistory.Window) * (PlotWidth - 1));
                int y = Mathf.RoundToInt(Mathf.Clamp01((float)Value(b, kind, series) / ymax) * (PlotHeight - 3));
                if (prior)
                {
                    Line(px, py, x, y, color);
                }
                else
                {
                    Pixel(x, y, color);
                    Pixel(x, y + 1, color);
                }
                prior = true;
                px = x;
                py = y;
            }
        }
        if (_plots[kind] == null)
        {
            _plots[kind] = new Texture2D(PlotWidth, PlotHeight, TextureFormat.RGBA32, false)
            {
                name = "Hi-Z overlay history",
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
            };
        }

        _plots[kind].SetPixels32(_pixels);
        _plots[kind].Apply(false, false);
    }

    #endregion

    #region Drawing

    private void Styles()
    {
        if (_title != null)
            return;
        _title = new GUIStyle(GUI.skin.label) { fontSize = 15, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleLeft, clipping = TextClipping.Clip };
        _title.normal.textColor = White;
        _left = new GUIStyle(_title) { fontSize = 12, fontStyle = FontStyle.Normal };
        _right = new GUIStyle(_left) { alignment = TextAnchor.MiddleRight };
        _small = new GUIStyle(_left) { fontSize = 11 };
        _small.normal.textColor = Muted;
        _smallRight = new GUIStyle(_small) { alignment = TextAnchor.MiddleRight };
    }

    private static void Fill(Rect rect, Color color)
    {
        GUI.color = color;
        GUI.DrawTexture(rect, Texture2D.whiteTexture);
        GUI.color = Color.white;
    }

    private void Row(int index, string label, string value, string scale)
    {
        float y = 60 + 65 * index;
        GUI.Label(new Rect(16, y, 245, 18), label, _left);
        if (index == 2)
        {
            var saved = GUI.contentColor;
            GUI.contentColor = WriteColor;
            GUI.Label(new Rect(180, y, 120, 18), _writes, _right);
            GUI.contentColor = HideColor;
            GUI.Label(new Rect(300, y, 85, 18), _hides, _right);
            GUI.contentColor = RevealColor;
            GUI.Label(new Rect(385, y, 99, 18), _reveals, _right);
            GUI.contentColor = saved;
        }
        else
        {
            GUI.Label(new Rect(170, y, 314, 18), value, _right);
        }

        if (_plots[index] != null)
            GUI.DrawTexture(new Rect(16, y + 21, PlotWidth, PlotHeight), _plots[index]);
        GUI.Label(new Rect(24, y + 22, 115, 16), scale, _small);
    }

    /// <summary>
    /// Paints the cached panel at the origin of the current GUI matrix. Repaint events only; restores the GUI colors it changes.
    /// </summary>
    internal void Draw()
    {
        Styles();
        var saved = GUI.color;
        var content = GUI.contentColor;
        var background = GUI.backgroundColor;
        try
        {
            GUI.color = GUI.contentColor = Color.white;
            Fill(new Rect(0, 0, Width, Height), Ink);
            Fill(new Rect(0, 0, 3, Height), new Color(.25f, .65f, .85f));
            GUI.Label(new Rect(16, 10, 215, 23), _caption, _title);
            GUI.Label(new Rect(220, 10, 264, 23), _mode, _right);
            GUI.Label(new Rect(16, 35, 468, 18), _policy, _small);
            Row(0, "Game frame interval", _frame, _frameScale);
            Row(1, "Hi-Z CPU / frame (excl. UI)", _cpu, _cpuScale);
            Row(2, "Renderer changes / s", "", _changeScale);
            Row(3, "Hidden · all eligible renderers", _hidden, "0–100%");
            GUI.Label(new Rect(16, 320, 468, 18), _health, _small);
            GUI.Label(new Rect(16, 342, 468, 16), _footer, _small);
            if (_warning.Length > 0)
            {
                Fill(new Rect(12, 365, 476, 21), new Color(.29f, .20f, .08f));
                GUI.Label(new Rect(18, 366, 464, 18), _warning, _left);
            }
        }
        finally
        {
            GUI.color = saved;
            GUI.contentColor = content;
            GUI.backgroundColor = background;
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        for (int i = 0; i < _plots.Length; i++)
        {
            if (_plots[i] != null)
            {
                if (Application.isPlaying)
                    UnityEngine.Object.Destroy(_plots[i]);
                else
                    UnityEngine.Object.DestroyImmediate(_plots[i]);
                _plots[i] = null;
            }
        }
    }

    #endregion
}
