using System.Text;
using System.Diagnostics;

public sealed class ProgressBar : IDisposable
{
    // escape symbol (hex 1B, ^[)
    private const string ESC = "\x1b";

    // spinner
    private static readonly string[] SPINNER_ASCII = ["|", "/", "-", "\\"];
    private static readonly string[] SPINNER_UNICODE = ["⣾", "⣽", "⣻", "⢿", "⡿", "⣟", "⣯", "⣷"];

    // progress bar styling
    private const int ETA_WIDTH = 15;
    private const int BAR_WIDTH = 40;
    private const int SPINNER_WIDTH = 1;

    // class data
    private readonly int _total;
    private readonly int _countWidth; // "N/N width
    private readonly int _fixedWidth; // no progress bar message

    private readonly bool _enabled;
    private readonly string[] _spinner;

    // timer
    private readonly Timer? _timer;
    private readonly object _drawLock = new();
    private readonly Stopwatch _stopwatch = Stopwatch.StartNew();

    // internal sets
    private int _pos;
    private int _tick;
    private int _rows;
    private int _cols;
    private volatile string _msg = "";
    private bool _disposed;

    public ProgressBar(int total)
    {
        _total = Math.Max(0, total);
        _countWidth = $"{_total}/{_total}".Length;

        // spinner + " [" + time(8) + "] [" + "] " + count + eta + "  "
        _fixedWidth = SPINNER_WIDTH + 2 + 8 + 3 + 2 + _countWidth + ETA_WIDTH + 2;

        _enabled = !Console.IsOutputRedirected;
        _spinner = Console.OutputEncoding.CodePage == 65001 ? SPINNER_UNICODE : SPINNER_ASCII;
    
        if (!_enabled)
            return;

        ReserveLastRow();
        Draw();

        _timer = new Timer(x => { Interlocked.Increment(ref _tick); Draw(); }, null, 80, 80);
        Console.CancelKeyPress += OnCancelKeyPress;
    }

    private void OnCancelKeyPress(object? sender, ConsoleCancelEventArgs e) => Dispose();

    public void Increment(string? message = null)
    {
        Interlocked.Increment(ref _pos);
        if (message is not null)
            _msg = message;
    }

    public void Dispose()
    {
        if (!_enabled)
            return;

        _timer?.Dispose();
        Console.CancelKeyPress -= OnCancelKeyPress;

        lock (_drawLock)
        {
            if (_disposed)
                return;
            _disposed = true;

            // cler previous logs
            WriteAtomic($"{ESC}[r{ESC}[?25h{ESC}[?1049l");

            string finalLine = BuildLine(_cols);
            WriteAtomic(
                $"{ESC}7{ESC}[r{ESC}8" +                   // remove scroll regin witout changing cursor position
                $"{ESC}7{ESC}[{_rows};1H{ESC}[2K{ESC}8" +  // clear the last line in the terminal
                $"{ESC}[?25h" +                            // show the cursor again
                finalLine + "\n"
            );
        }
    }

    private void ReserveLastRow()
    {
        _rows = Console.WindowHeight;
        _cols = Console.WindowWidth;

        WriteAtomic($"{ESC}[?1049h{ESC}[1;{_rows - 1}r{ESC}[1;1H{ESC}[?25l");

        var sb = new StringBuilder();
        // one cursor line
        int row = Console.CursorTop - Console.WindowTop + 1;
        if (row >= _rows)
        {
            // cursor is in the last row, move up one row and clear it
            sb.Append('\n').Append(ESC).Append("[1A");
            row = _rows - 1;
        }

        // DECSTBM moves the curso to adjust it
        sb.Append($"{ESC}[1;{_rows - 1}r{ESC}[{row};1H{ESC}[?25l");
        WriteAtomic(sb.ToString());
    }

    private static readonly Stream StdOut = Console.OpenStandardOutput();

    private void Draw()
    {
        lock (_drawLock)
        {
            if (_disposed)
                return;

            var sb = new StringBuilder(256);

            int rows = Console.WindowHeight;
            int cols = Console.WindowWidth;
            if (rows != _rows || cols != _cols)
            {
                sb.Append($"{ESC}7{ESC}[{Math.Min(_rows, rows)};1H{ESC}[2K{ESC}[1;{rows - 1}r{ESC}8");
                _rows = rows;
                _cols = cols;
            }

            sb.Append($"{ESC}7")
              .Append($"{ESC}[?7l")
              .Append($"{ESC}[{_rows};1H{ESC}[2K")
              .Append(BuildLine(cols))
              .Append($"{ESC}[?7h")
              .Append($"{ESC}8");

            sb.Insert(0, $"{ESC}[?2026h").Append($"{ESC}[?2026l");
            WriteAtomic(sb.ToString());
        }
    }

    private static void WriteAtomic(string text)
    {
        var bytes = Console.OutputEncoding.GetBytes(text);

        lock (StdOut)
        {
            Console.Out.Flush();
            StdOut.Write(bytes, 0, bytes.Length);
            StdOut.Flush();
        }
    }

    private static string FormatElapsed(TimeSpan t) =>
        $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";

    private static string Truncate(string text, int max)
    {
        text = text.ReplaceLineEndings(" ");
        return text.Length <= max ? text : text[..max];
    }

    private string Bar(int pos, int width)
    {
        double fraction = _total == 0 ? 1 : (double)pos / _total;
        double fill = fraction * width;
        int full = Math.Min((int)fill, width);
        bool head = fill > 0 && full < width;
        int rest = width - full - (head ? 1 : 0);

        // {bar:40.cyan/blue} with progress_chars("#>-")
        return $"{ESC}[36m{new string('#', full)}{(head ? ">" : "")}{ESC}[0m" +
               $"{ESC}[34m{new string('-', rest)}{ESC}[0m";
    }

    private string BuildLine(int cols)
    {
        int pos = Math.Min(Volatile.Read(ref _pos), _total);
        string spin = _spinner[Volatile.Read(ref _tick) % _spinner.Length];

        int barWidth = Math.Clamp(cols - 1 - _fixedWidth, 10, BAR_WIDTH);
        int room = cols - 1 - _fixedWidth - barWidth;

        string count = $"{pos}/{_total}".PadLeft(_countWidth);
        string msg = room > 0 ? Truncate(_msg, room) : "";

        var elapsed = _stopwatch.Elapsed;
        string eta = pos == 0
            ? "--:--:--"
            : FormatElapsed(TimeSpan.FromTicks(elapsed.Ticks / pos * (_total - pos)));

        return $"{ESC}[32m{spin}{ESC}[0m [{FormatElapsed(elapsed)}] [{Bar(pos, barWidth)}] {count} (ETA {eta})  {msg}";
    }
}