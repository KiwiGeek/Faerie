using Faerie.Presentation;

namespace Faerie.Terminal;

/// <summary>
/// A text screen model that stores <b>logical lines</b> (runs of styled text separated only by hard
/// newlines) and word-wraps them to the current width on demand. Because wrapping is dynamic, the
/// display re-paginates automatically when the width changes (window resize or font zoom). It
/// implements the engine's <see cref="ITerminal"/> and adds a non-scrolling title row and an optional
/// status row. Scrollback is simply the wrapped rows above the visible window -- no separate store.
/// </summary>
public sealed class TerminalBuffer : ITerminal
{
    /// <summary>Maximum retained logical lines (older lines are trimmed).</summary>
    public const int MaxLines = 5000;

    /// <summary>Shortest illustration block, in wrapped rows.</summary>
    public const int MinImageRows = 6;

    /// <summary>Tallest illustration block, in wrapped rows (~320px at VGA 8×16).</summary>
    public const int MaxImageRows = 20;

    /// <summary>Used when the host has not yet measured the bitmap (16:9 cinematic).</summary>
    public const double DefaultImageAspect = 16.0 / 9.0;

    /// <summary>IBM VGA 8×16 cell width/height. Hosts overwrite this from real font metrics.</summary>
    public const double DefaultCellAspect = 8.0 / 16.0;

    private readonly record struct Run(string Text, TextStyle Style);

    private sealed class Line
    {
        public List<Run> Runs { get; } = [];
        public string? ImageSpec { get; set; }
    }

    /// <summary>
    /// Rows to reserve so a full-width still keeps <paramref name="imageAspect"/> (width/height).
    /// Caps on wide terminals; the renderer pillarboxes instead of stretching.
    /// </summary>
    public static int ImageDisplayRows(int columns, double cellAspect, double imageAspect, int visibleRows)
    {
        columns = Math.Max(1, columns);
        if (cellAspect <= 0) cellAspect = DefaultCellAspect;
        if (imageAspect <= 0) imageAspect = DefaultImageAspect;
        int natural = Math.Max(1, (int)Math.Round(columns * cellAspect / imageAspect, MidpointRounding.AwayFromZero));
        int cap = Math.Clamp(visibleRows - 2, MinImageRows, MaxImageRows);
        return Math.Clamp(natural, MinImageRows, cap);
    }

    /// <summary>Top-left and size of an image fitted inside a box, preserving aspect ratio.</summary>
    public readonly record struct FittedRect(double X, double Y, double Width, double Height);

    /// <summary>
    /// Places an image of <paramref name="imageAspect"/> (width/height) inside a box, letterboxing
    /// or pillarboxing as needed. Origin is the box's top-left.
    /// </summary>
    public static FittedRect FitImage(double boxW, double boxH, double imageAspect)
    {
        if (boxW <= 0 || boxH <= 0) return new(0, 0, 0, 0);
        if (imageAspect <= 0) imageAspect = DefaultImageAspect;
        double destW = boxW;
        double destH = destW / imageAspect;
        if (destH > boxH)
        {
            destH = boxH;
            destW = destH * imageAspect;
        }

        return new((boxW - destW) / 2, (boxH - destH) / 2, destW, destH);
    }

    /// <summary>One wrapped display row of a location illustration (a horizontal slice of the bitmap).</summary>
    public readonly record struct WrappedImage(string Spec, int Slice, int SliceCount);

    private readonly List<Line> _lines = [];
    private GlyphCell[]? _titleRow;
    private GlyphCell[]? _statusRow;
    private bool _titleEnabled;
    private bool _statusEnabled;

    // Wrap cache (rebuilt when content or width changes).
    private List<GlyphCell[]>? _wrapCache;
    private List<int> _rowLine = [];   // logical-line index each wrapped row belongs to (paragraph map)
    private List<WrappedImage?> _rowImage = [];
    private int _wrapWidth = -1;
    private double _wrapCellAspect = -1;
    private int _cursorRow;
    private int _cursorCol;
    private double _cellAspect = DefaultCellAspect;
    private Func<string, (int Width, int Height)?>? _resolveImageSize;

    public TerminalBuffer(int columns = 80, int rows = 25, TextStyle? defaultStyle = null)
    {
        Columns = Math.Max(1, columns);
        Rows = Math.Max(1, rows);
        DefaultStyle = defaultStyle ?? new TextStyle(TerminalColor.LightGray, TerminalColor.Black);
        _lines.Add(new Line());
    }

    public int Columns { get; private set; }
    public int Rows { get; private set; }
    public TextStyle DefaultStyle { get; }

    public int TextTop => _titleEnabled ? 1 : 0;
    public int TextBottom => _statusEnabled ? Rows - 2 : Rows - 1;
    public int VisibleRows => Math.Max(1, TextBottom - TextTop + 1);

    public bool SupportsBars => true;
    public bool TitleEnabled => _titleEnabled;
    public bool StatusEnabled => _statusEnabled;

    /// <summary>Columns reserved for host window chrome at the left of the title bar (issue #116).</summary>
    public int TitleBarInsetLeft { get; set; }

    /// <summary>Columns reserved for host window chrome at the right of the title bar (issue #116).</summary>
    public int TitleBarInsetRight { get; set; }

    /// <summary>True once a title-bar row has been set (i.e. the game defined a title bar).</summary>
    public bool HasTitleContent => _titleRow is not null;

    /// <summary>Glyph cell width/height. VGA 8×16 is 0.5; the Avalonia host sets this from the font.</summary>
    public double CellAspect
    {
        get => _cellAspect;
        set
        {
            if (value <= 0) value = DefaultCellAspect;
            if (Math.Abs(_cellAspect - value) < 0.0001) return;
            _cellAspect = value;
            Dirty();
        }
    }

    /// <summary>
    /// Optional host lookup for a still's pixel size so wrap can reserve the right number of rows.
    /// Return null to fall back to <see cref="DefaultImageAspect"/>.
    /// </summary>
    public Func<string, (int Width, int Height)?>? ResolveImageSize
    {
        get => _resolveImageSize;
        set
        {
            _resolveImageSize = value;
            Dirty();
        }
    }

    public event Action? Invalidated;

    // ---- ITerminal ------------------------------------------------------------------------

    public void Write(string text, TextStyle style)
    {
        foreach (string part in SplitKeepingNewlines(text))
        {
            if (part == "\n") _lines.Add(new Line());
            else if (part.Length > 0) _lines[^1].Runs.Add(new Run(part, style));
        }
        TrimAndInvalidate();
    }

    public void NewLine()
    {
        _lines.Add(new Line());
        TrimAndInvalidate();
    }

    public void WriteImage(string spec)
    {
        if (string.IsNullOrWhiteSpace(spec)) return;
        if (_lines[^1].Runs.Count > 0 || _lines[^1].ImageSpec is not null)
            _lines.Add(new Line());
        _lines[^1].ImageSpec = spec;
        _lines.Add(new Line());
        TrimAndInvalidate();
    }

    public void OverwriteLine(string text, TextStyle style)
    {
        if (_lines.Count == 0) _lines.Add(new Line());
        Line line = _lines[^1];
        line.Runs.Clear();
        line.ImageSpec = null;
        if (text.Length > 0)
            line.Runs.Add(new Run(text, style));
        TrimAndInvalidate();
    }

    public void Clear()
    {
        _lines.Clear();
        _lines.Add(new Line());
        Dirty();
    }

    public void ConfigureBars(bool titleBar, bool statusBar)
    {
        _titleEnabled = titleBar;
        _statusEnabled = statusBar;
        Dirty();
    }

    public void SetTitleBar(IReadOnlyList<GlyphCell> cells) { _titleRow = Fit(cells); Invalidated?.Invoke(); }
    public void SetStatusBar(IReadOnlyList<GlyphCell>? cells) { _statusRow = cells is null ? null : Fit(cells); Invalidated?.Invoke(); }

    /// <summary>Changes the grid dimensions. Wrapping (and thus pagination) recomputes for the new width.</summary>
    public void Resize(int columns, int rows)
    {
        columns = Math.Max(1, columns);
        rows = Math.Max(1, rows);
        if (columns == Columns && rows == Rows) return;
        Columns = columns;
        Rows = rows;
        _titleRow = null;
        _statusRow = null;
        Dirty();
    }

    // ---- display --------------------------------------------------------------------------

    public GlyphCell? TitleCell(int col) => _titleRow is null || col >= _titleRow.Length ? null : _titleRow[col];
    public GlyphCell? StatusCell(int col) => _statusRow is null || col >= _statusRow.Length ? null : _statusRow[col];

    /// <summary>All wrapped display rows for the current width (cached).</summary>
    public IReadOnlyList<GlyphCell[]> WrappedRows()
    {
        if (_wrapCache is not null && _wrapWidth == Columns && _wrapCellAspect == _cellAspect)
            return _wrapCache;
        Rewrap();
        return _wrapCache!;
    }

    /// <summary>
    /// Logical-line index for each wrapped row (parallel to <see cref="WrappedRows"/>). Hard newlines
    /// delimit logical lines; a long line may span several wrapped rows sharing the same index.
    /// </summary>
    public IReadOnlyList<int> WrappedRowLines()
    {
        WrappedRows();
        return _rowLine;
    }

    /// <summary>Illustration slice for each wrapped row, or null when the row is text.</summary>
    public IReadOnlyList<WrappedImage?> WrappedRowImages()
    {
        WrappedRows();
        return _rowImage;
    }

    /// <summary>The caret position (wrapped row index and column) at the end of all content.</summary>
    public (int row, int col) CursorPosition()
    {
        WrappedRows();
        return (_cursorRow, _cursorCol);
    }

    // ---- internals ------------------------------------------------------------------------

    private void Dirty()
    {
        _wrapCache = null;
        Invalidated?.Invoke();
    }

    private void TrimAndInvalidate()
    {
        if (_lines.Count > MaxLines)
            _lines.RemoveRange(0, _lines.Count - MaxLines);
        Dirty();
    }

    private int RowsForImage(string spec)
    {
        double imageAspect = DefaultImageAspect;
        if (_resolveImageSize?.Invoke(spec) is { } size && size.Width > 0 && size.Height > 0)
            imageAspect = (double)size.Width / size.Height;
        return ImageDisplayRows(Columns, _cellAspect, imageAspect, VisibleRows);
    }

    private void Rewrap()
    {
        int w = Columns;
        List<GlyphCell[]> rows = [];
        List<int> rowLine = [];
        List<WrappedImage?> rowImage = [];
        GlyphCell blank = new(' ', DefaultStyle);

        List<GlyphCell> cur = [];
        int lastRowLen = 0;
        int logicalLine = 0;

        foreach (Line line in _lines)
        {
            if (line.ImageSpec is { } spec)
            {
                int slices = RowsForImage(spec);
                GlyphCell[] empty = new GlyphCell[w];
                for (int i = 0; i < w; i++) empty[i] = blank;
                for (int slice = 0; slice < slices; slice++)
                {
                    rows.Add(empty);
                    rowLine.Add(logicalLine);
                    rowImage.Add(new WrappedImage(spec, slice, slices));
                }

                lastRowLen = 0;
                logicalLine++;
                continue;
            }

            List<GlyphCell> word = [];
            bool wrapContinuation = false;

            void FlushRow()
            {
                GlyphCell[] arr = new GlyphCell[w];
                for (int i = 0; i < w; i++) arr[i] = i < cur.Count ? cur[i] : blank;
                rows.Add(arr);
                rowLine.Add(logicalLine);
                rowImage.Add(null);
                lastRowLen = cur.Count;
                cur.Clear();
                wrapContinuation = true;
            }

            void EmitWord()
            {
                if (word.Count == 0) return;
                if (word.Count > w)
                {
                    // Word longer than a row: hard-break it.
                    foreach (GlyphCell c in word)
                    {
                        if (cur.Count >= w) FlushRow();
                        cur.Add(c);
                    }
                    word.Clear();
                    return;
                }
                if (cur.Count + word.Count > w) FlushRow();
                cur.AddRange(word);
                word.Clear();
            }

            foreach (Run run in line.Runs)
            {
                foreach (char ch in run.Text)
                {
                    if (ch == ' ')
                    {
                        EmitWord();
                        if (cur.Count >= w) FlushRow();
                        // Keep indent on a logical line; drop a wrap-break space at the start of a continuation row.
                        else if (cur.Count > 0 || !wrapContinuation)
                            cur.Add(new GlyphCell(' ', run.Style));
                    }
                    else
                    {
                        word.Add(new GlyphCell(ch, run.Style));
                    }
                }
            }

            EmitWord();
            FlushRow(); // each logical line ends with a hard break -> at least one display row
            logicalLine++;
        }

        // The caret sits at the end of the final logical line's last display row.
        _cursorRow = rows.Count - 1;
        _cursorCol = lastRowLen;

        _wrapCache = rows;
        _rowLine = rowLine;
        _rowImage = rowImage;
        _wrapWidth = w;
        _wrapCellAspect = _cellAspect;
    }

    private GlyphCell[] Fit(IReadOnlyList<GlyphCell> cells)
    {
        GlyphCell[] row = new GlyphCell[Columns];
        TextStyle fill = cells.Count > 0 ? cells[0].Style : DefaultStyle;
        for (int c = 0; c < Columns; c++)
            row[c] = c < cells.Count ? cells[c] : new GlyphCell(' ', fill);
        return row;
    }

    private static IEnumerable<string> SplitKeepingNewlines(string text)
    {
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                if (i > start) yield return text[start..i];
                yield return "\n";
                start = i + 1;
            }
            else if (text[i] == '\r')
            {
                if (i > start) yield return text[start..i];
                start = i + 1;
            }
        }
        if (start < text.Length) yield return text[start..];
    }
}
