using System.Text;

namespace AutoTest.Desktop.Shell;

/// <summary>
/// Production-window fallback for USB scanners presenting as ordinary keyboards.
/// Only a rapid, character-by-character scan is considered; never interpret
/// pasted text, a text editor's contents, or an arbitrary Enter as a barcode.
/// </summary>
public sealed class ProductionKeyboardWedgeCapture
{
    private readonly StringBuilder _buffer = new();
    private DateTimeOffset? _first;
    private DateTimeOffset? _last;
    private int _keyEvents;

    public int PendingLength => _buffer.Length;

    public void Clear()
    {
        _buffer.Clear();
        _first = null;
        _last = null;
        _keyEvents = 0;
    }

    public void PushText(string text, DateTimeOffset now)
    {
        if (text.Length != 1 || char.IsControl(text[0]))
        {
            Clear();
            return;
        }
        if (_last is { } last && now - last > TimeSpan.FromMilliseconds(250))
            Clear();
        if (_buffer.Length >= 512)
        {
            Clear();
            return;
        }
        _first ??= now;
        _last = now;
        _buffer.Append(text[0]);
        _keyEvents++;
    }

    public string? Terminate(DateTimeOffset now) => Complete(now);

    public string? Flush(DateTimeOffset now) =>
        _last is { } last && now - last >= TimeSpan.FromMilliseconds(450)
            ? Complete(now) : null;

    private string? Complete(DateTimeOffset now)
    {
        var value = _buffer.ToString();
        var isScan = LooksLikeFastKeyboardScan(value, _first, now, _keyEvents);
        Clear();
        return isScan ? value : null;
    }

    public static bool LooksLikeFastKeyboardScan(string barcode, DateTimeOffset? first,
        DateTimeOffset finished, int individualKeyEvents)
    {
        if (barcode.Length is < 6 or > 512 || individualKeyEvents < 6 ||
            individualKeyEvents != barcode.Length || first is not { } start ||
            finished < start || barcode.Any(char.IsControl))
            return false;

        var budget = TimeSpan.FromMilliseconds(
            Math.Min(4000, Math.Max(900, barcode.Length * 85 + 650)));
        return finished - start <= budget;
    }
}
