using System.Globalization;

namespace LineTrace.Report.Helpers;

internal static class HtmlHelper
{
    public static void Text(TextWriter w, ReadOnlySpan<char> text)
    {
        foreach (char c in text)
        {
            switch (c)
            {
                case '<': w.Write("&lt;"); break;
                case '>': w.Write("&gt;"); break;
                case '&': w.Write("&amp;"); break;
                case '"': w.Write("&quot;"); break;
                default: w.Write(c); break;
            }
        }
    }

    public static void Time(TextWriter w, double ns)
    {
        ns = Math.Max(0, ns);
        if (ns < 999.5)
        {
            Value(w, ns, "0");
            w.Write(" ns");
        }
        else if (ns < 999_500)
        {
            Significant(w, ns / 1_000);
            w.Write(" μs");
        }
        else if (ns < 999_500_000)
        {
            Significant(w, ns / 1_000_000);
            w.Write(" ms");
        }
        else
        {
            Significant(w, ns / 1_000_000_000);
            w.Write(" s");
        }
    }

    public static void Bytes(TextWriter w, double bytes)
    {
        if (Math.Abs(bytes) < 1024)
        {
            Value(w, bytes, "0");
            w.Write(" B");
        }
        else if (Math.Abs(bytes) < 1024 * 1024)
        {
            Value(w, bytes / 1024, "0.0");
            w.Write(" KB");
        }
        else
        {
            Value(w, bytes / (1024 * 1024), "0.0");
            w.Write(" MB");
        }
    }

    public static void Count(TextWriter w, double value) => Value(w, value, value == Math.Floor(value) ? "0" : "0.##");

    public static void Value<T>(TextWriter w, T value, ReadOnlySpan<char> format = default)
        where T : ISpanFormattable
    {
        Span<char> buffer = stackalloc char[64];
        value.TryFormat(buffer, out var length, format, CultureInfo.InvariantCulture);
        w.Write(buffer[..length]);
    }

    // Three significant digits: 4.12, 41.2, 412.
    private static void Significant(TextWriter w, double value) =>
        Value(w, value, value < 9.995 ? "0.00" : value < 99.95 ? "0.0" : "0");
}
