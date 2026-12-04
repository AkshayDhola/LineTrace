using System.Runtime.InteropServices;
using LineTrace.Report.Helpers;
using LineTrace.Trace;

namespace LineTrace.Report;

internal static class HtmlReport
{
    private const double FoldShare = 1;  // calls under this % of the case's time and allocations are folded into "+ N more"

    public static void Write(string path, string title, List<TraceSession> sessions)
    {
        var lineHooks = false;
        double maxTime = 0, maxAlloc = 0;
        foreach (var session in sessions)
        {
            lineHooks |= HasLines(session.Root);
            maxTime = Math.Max(maxTime, session.Root.InclusiveNanoseconds / session.Iterations);
            maxAlloc = Math.Max(maxAlloc, session.Root.InclusiveBytes / (double)session.Iterations);
        }

        using var w = new StreamWriter(path);
        w.Write(HtmlTemplate.Head);
        HtmlHelper.Text(w, title);
        w.Write(HtmlTemplate.Body);
        HtmlHelper.Text(w, title);
        w.Write("</h1>\n<p class=\"meta\">");
        HtmlHelper.Value(w, DateTime.Now, "yyyy-MM-dd HH:mm");
        w.Write(" · ");
        HtmlHelper.Text(w, RuntimeInformation.FrameworkDescription);
        w.Write(" · ");
        HtmlHelper.Text(w, RuntimeInformation.OSDescription);
        w.Write(' ');
        HtmlHelper.Value(w, RuntimeInformation.ProcessArchitecture);
        w.Write(" · ");
        HtmlHelper.Value(w, Environment.ProcessorCount);
        w.Write(" CPUs · ");
        w.Write(lineHooks ? "line hooks" : "method level");
        w.Write("</p>\n");

        w.Write(HtmlTemplate.CasesHead);
        for (var i = 0; i < sessions.Count; i++)
        {
            var root = sessions[i].Root;
            double n = sessions[i].Iterations;
            w.Write("<tr><td><a href=\"#case-");
            HtmlHelper.Value(w, i);
            w.Write("\">");
            HtmlHelper.Text(w, CaseName(sessions[i]));
            w.Write("</a></td><td>");
            Bar(w, root.InclusiveNanoseconds / n, maxTime, null);
            HtmlHelper.Time(w, root.InclusiveNanoseconds / n);
            w.Write("</b></td><td>");
            Bar(w, root.InclusiveBytes / n, maxAlloc, "a");
            HtmlHelper.Bytes(w, root.InclusiveBytes / n);
            w.Write("</b></td><td>");
            HtmlHelper.Count(w, n);
            w.Write("</td></tr>\n");
        }

        w.Write(HtmlTemplate.Notes);
        var sources = new Dictionary<string, string[]>();
        for (var i = 0; i < sessions.Count; i++)
        {
            Case(w, i, sessions[i], sources);
        }

        w.Write(HtmlTemplate.End);
    }

    private static string CaseName(TraceSession session) =>
        session.Root.Nodes.Count > 0 ? session.Root.Nodes[0].Name : "trace";

    private static void Case(TextWriter w, int index, TraceSession session, Dictionary<string, string[]> sources)
    {
        var root = session.Root;
        var tree = new Tree(w, session.Iterations, root.InclusiveNanoseconds, root.InclusiveBytes, sources);
        MaxLine(root, ref tree.MaxSelf, ref tree.MaxSelfAlloc);

        w.Write("\n<section id=\"case-");
        HtmlHelper.Value(w, index);
        w.Write("\">\n<h2>");
        HtmlHelper.Text(w, CaseName(session));
        w.Write("</h2>\n<p class=\"meta\">");
        HtmlHelper.Time(w, root.InclusiveNanoseconds / tree.N);
        w.Write(" · ");
        HtmlHelper.Bytes(w, root.InclusiveBytes / tree.N);
        w.Write(" allocated · ");
        HtmlHelper.Count(w, tree.N);
        w.Write(tree.N == 1 ? " iteration" : " iterations");
        w.Write("</p>\n");

        w.Write(HtmlTemplate.TreeHead);
        Calls(tree, root.Nodes, 0, fold: false);
        w.Write("</div>\n</section>\n");
    }

    private sealed class Tree(TextWriter w, double n, double total, double totalBytes, Dictionary<string, string[]> sources)
    {
        public readonly TextWriter W = w;
        public readonly double N = n;
        public readonly double Total = total;
        public readonly double TotalBytes = totalBytes;
        public readonly Dictionary<string, string[]> Sources = sources;
        public double MaxSelf;
        public double MaxSelfAlloc;

        public double Share(TraceNode node) => Total > 0 ? Math.Clamp(node.InclusiveNanoseconds / Total * 100, 0, 100) : 0;

        public double AllocShare(TraceNode node) => TotalBytes > 0 ? Math.Clamp(node.InclusiveBytes / TotalBytes * 100, 0, 100) : 0;

        // A call that costs little time but allocates a real share of the case's memory stays visible.
        public bool Shown(TraceNode node) => Share(node) >= FoldShare || AllocShare(node) >= FoldShare;
    }

    // A traced method, then its executed lines (source order), then calls it made outside any line.
    private static void Method(Tree t, TraceNode node, int depth)
    {
        var lines = new List<TraceNode>();
        var calls = new List<TraceNode>();
        foreach (var child in node.Nodes)
        {
            (child.Line > 0 ? lines : calls).Add(child);
        }

        Row(t.W, "m", depth);
        HtmlHelper.Text(t.W, node.Name);
        t.W.Write("</span>");
        Cells(t, node, t.Share(node), heat: false);
        t.W.Write("</p>\n");

        if (lines.Count > 0)
        {
            lines.Sort((a, b) => a.Line.CompareTo(b.Line));
            var source = Source(node.SourceFile, t.Sources);
            var dedent = Dedent(source, lines);
            foreach (var line in lines)
            {
                Line(t, line, depth + 1, source, dedent);
            }
        }

        // Only tiny calls and no lines: their cost is already in this row's Time.
        if (lines.Count > 0 || calls.Exists(t.Shown))
        {
            Calls(t, calls, depth + 1, fold: true);
        }
    }

    private static void Line(Tree t, TraceNode line, int depth, string[] source, int dedent)
    {
        Row(t.W, "l", depth);
        t.W.Write("<i>");
        HtmlHelper.Value(t.W, line.Line);
        t.W.Write("</i>");
        if (line.Line <= source.Length)
        {
            var text = source[line.Line - 1].AsSpan();
            var indent = text.Length - text.TrimStart().Length;
            HtmlHelper.Text(t.W, text[Math.Min(dedent, indent)..].TrimEnd());
        }

        t.W.Write("</span>");
        Cells(t, line, t.Share(line), heat: true);
        t.W.Write("</p>\n");

        // Only tiny calls: their cost is already in the line's Time.
        if (line.Nodes.Exists(t.Shown))
        {
            Calls(t, line.Nodes, depth + 1, fold: true);
        }
    }

    // Calls hottest first; with fold on, the ones under FoldShare become one "+ N more" row.
    private static void Calls(Tree t, List<TraceNode> nodes, int depth, bool fold)
    {
        var sorted = new List<TraceNode>(nodes);
        sorted.Sort((a, b) => b.Ticks.CompareTo(a.Ticks));
        int folded = 0;
        double time = 0, bytes = 0;
        foreach (var node in sorted)
        {
            if (fold && !t.Shown(node))
            {
                folded++;
                time += node.InclusiveNanoseconds;
                bytes += node.InclusiveBytes;
                continue;
            }

            if (!node.IsExternal)
            {
                Method(t, node, depth);
                continue;
            }

            Row(t.W, "x", depth);
            HtmlHelper.Text(t.W, node.Name);
            t.W.Write("<em>external</em></span>");
            Cells(t, node, t.Share(node), heat: false);
            t.W.Write("</p>\n");

            // Traced code can run beneath an external call: a deep run into a referenced project that is reached
            // through a library virtual (an override of DbCommand.ExecuteNonQuery, Stream.Read, ...), or a callback.
            if (node.Nodes.Exists(t.Shown))
            {
                Calls(t, node.Nodes, depth + 1, fold: true);
            }
        }

        if (folded == 0)
        {
            return;
        }

        Row(t.W, "f", depth);
        t.W.Write("+ ");
        HtmlHelper.Value(t.W, folded);
        t.W.Write(" more &lt; 1%</span>");
        var share = t.Total > 0 ? Math.Clamp(time / t.Total * 100, 0, 100) : 0;
        t.W.Write("<b>");
        HtmlHelper.Value(t.W, share, "0.0");
        t.W.Write("%</b><span></span><span>");
        HtmlHelper.Time(t.W, time / t.N);
        t.W.Write("</span><span></span><span>");
        HtmlHelper.Bytes(t.W, bytes / t.N);
        t.W.Write("</span><span></span></p>\n");
    }

    // Opens a row and its first, indented cell; the caller writes the name and closes the span.
    private static void Row(TextWriter w, string kind, int depth)
    {
        w.Write("<p class=\"");
        w.Write(kind);
        w.Write("\">");
        Name(w, depth);
    }

    private static void Name(TextWriter w, int depth)
    {
        if (depth == 0)
        {
            w.Write("<span>");
            return;
        }

        w.Write("<span style=\"--d:");
        HtmlHelper.Value(w, depth);
        w.Write("\">");
    }

    private static void Cells(Tree t, TraceNode node, double share, bool heat)
    {
        var w = t.W;
        if (share < 0.5)
        {
            w.Write("<b>"); // nothing to draw
        }
        else
        {
            Bar(w, share, 100, null);
        }

        HtmlHelper.Value(w, share, "0.0");
        w.Write("%</b><span>");
        HtmlHelper.Count(w, node.Calls / t.N);
        w.Write("</span><span>");
        HtmlHelper.Time(w, node.InclusiveNanoseconds / t.N);
        w.Write("</span>");
        Heat(w, heat ? node.ExclusiveNanoseconds : 0, t.MaxSelf);
        HtmlHelper.Time(w, node.ExclusiveNanoseconds / t.N);
        w.Write("</span><span>");
        HtmlHelper.Bytes(w, node.InclusiveBytes / t.N);
        w.Write("</span>");
        Heat(w, heat ? node.ExclusiveBytes : 0, t.MaxSelfAlloc);
        HtmlHelper.Bytes(w, node.ExclusiveBytes / t.N);
        w.Write("</span>");
    }

    // Opens a <b> whose bottom meter is value / max wide; the caller writes the label and closes it.
    private static void Bar(TextWriter w, double value, double max, string? kind)
    {
        var width = max > 0 ? Math.Clamp(value / max * 100, 0, 100) : 0;
        w.Write(kind is null ? "<b style=\"--w:" : "<b class=\"a\" style=\"--w:");
        HtmlHelper.Value(w, width, "0");
        w.Write("%\">");
    }

    // Opens a cell, shaded by value / max when there is anything to shade.
    private static void Heat(TextWriter w, double value, double max)
    {
        var heat = max > 0 ? Math.Clamp(value / max, 0, 1) : 0;
        if (heat < 0.005)
        {
            w.Write("<span>");
            return;
        }

        w.Write("<span style=\"--h:");
        HtmlHelper.Value(w, heat, "0.##");
        w.Write("\">");
    }

    private static void MaxLine(TraceNode node, ref double maxSelf, ref double maxSelfAlloc)
    {
        foreach (var child in node.Nodes)
        {
            if (child.Line > 0)
            {
                maxSelf = Math.Max(maxSelf, child.ExclusiveNanoseconds);
                maxSelfAlloc = Math.Max(maxSelfAlloc, child.ExclusiveBytes);
            }

            MaxLine(child, ref maxSelf, ref maxSelfAlloc);
        }
    }

    private static bool HasLines(TraceNode node)
    {
        foreach (var child in node.Nodes)
        {
            if (child.Line > 0 || HasLines(child))
            {
                return true;
            }
        }

        return false;
    }

    // Common indent of the executed lines, so nested code keeps its relative indent.
    private static int Dedent(string[] source, List<TraceNode> lines)
    {
        var dedent = int.MaxValue;
        foreach (var line in lines)
        {
            if (line.Line > source.Length)
            {
                continue;
            }

            // The closing brace sits one level out from the body, so it does not count.
            var text = source[line.Line - 1];
            var trimmed = text.AsSpan().TrimStart();
            var indent = text.Length - trimmed.Length;
            if (indent < text.Length && trimmed[0] != '}')
            {
                dedent = Math.Min(dedent, indent);
            }
        }

        return dedent == int.MaxValue ? 0 : dedent;
    }

    private static string[] Source(string? file, Dictionary<string, string[]> sources)
    {
        if (file is null)
        {
            return [];
        }

        if (!sources.TryGetValue(file, out var lines))
        {
            lines = File.Exists(file) ? File.ReadAllLines(file) : [];
            for (var i = 0; i < lines.Length; i++)
            {
                lines[i] = lines[i].Replace("\t", "    "); // same string back when there is no tab
            }

            sources[file] = lines;
        }

        return lines;
    }
}
