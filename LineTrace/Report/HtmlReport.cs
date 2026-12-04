using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using LineTrace.Trace;

namespace LineTrace.Report;

internal static class HtmlReport
{
    private const string PageTemplateResource = "LineTrace.report.html";

    private static readonly Dictionary<string, string> Templates = new()
    {
        ["caseRow"] = """
            <tr><td><a href="#case-{{index}}">{{name}}</a></td><td><b style="--w:{{timeBar}}%">{{time}}</b></td><td><b class="a" style="--w:{{allocBar}}%">{{alloc}}</b></td><td>{{iterations}}</td></tr>
            """,
        ["caseSection"] = """
            <section id="case-{{index}}">
            <h2>{{name}}</h2>
            <p class="meta">{{time}} · {{alloc}} allocated · {{iterations}} · {{warmup}}</p>
            <div class="tree">
            <p class="th"><span>Method / line</span><span>Share</span><span>Calls</span><span>Time</span><span>Self</span><span>Alloc</span><span>Self alloc</span></p>
            {{rows}}</div>
            </section>
            """,
        ["treeRow"] = """
            <p class="{{kind}}"><span style="--d:{{depth}}">{{label}}</span><b{{bar}}>{{share}}%</b><span>{{calls}}</span><span>{{time}}</span><span{{selfHeat}}>{{self}}</span><span>{{alloc}}</span><span{{allocHeat}}>{{selfAlloc}}</span></p>
            """,
    };

    private readonly record struct CaseTotals(
        double Iterations,
        double TotalNanoseconds,
        double TotalBytes,
        double MaxLineSelfNanoseconds,
        double MaxLineSelfBytes);

    public static void Write(string path, string title, List<TraceSession> sessions)
    {
        var hasLineLevel = false;
        double maxCaseNanoseconds = 0, maxCaseBytes = 0;
        foreach (var session in sessions)
        {
            hasLineLevel |= GetAllNodes(session.Root).Any(node => node.Line > 0);
            maxCaseNanoseconds = Math.Max(maxCaseNanoseconds, session.Root.InclusiveNanoseconds / session.Iterations);
            maxCaseBytes = Math.Max(maxCaseBytes, session.Root.InclusiveBytes / (double)session.Iterations);
        }

        var caseRows = new StringBuilder();
        var caseSections = new StringBuilder();
        for (var index = 0; index < sessions.Count; index++)
        {
            var root = sessions[index].Root;
            double iterations = sessions[index].Iterations;
            caseRows.Append(FillTemplate(Templates["caseRow"],
            [
                ("index", FormatNumber(index)),
                ("name", EncodeHtml(GetCaseName(sessions[index]))),
                ("timeBar", FormatNumber(CalculatePercent(root.InclusiveNanoseconds / iterations, maxCaseNanoseconds))),
                ("time", FormatExecutionTime(root.InclusiveNanoseconds / iterations)),
                ("allocBar", FormatNumber(CalculatePercent(root.InclusiveBytes / iterations, maxCaseBytes))),
                ("alloc", FormatAllocatedBytes(root.InclusiveBytes / iterations)),
                ("iterations", FormatCount(iterations)),
            ]));
            caseSections.Append(BuildCaseSection(index, sessions[index]));
        }

        File.WriteAllText(path, FillTemplate(ReadPageTemplate(),
        [
            ("title", EncodeHtml(title)),
            ("date", DateTime.Now.ToString("yyyy MMMM dd", CultureInfo.InvariantCulture)),
            ("framework", EncodeHtml(RuntimeInformation.FrameworkDescription)),
            ("os", EncodeHtml(RuntimeInformation.OSDescription)),
            ("architecture", RuntimeInformation.ProcessArchitecture.ToString()),
            ("cpus", FormatNumber(Environment.ProcessorCount)),
            ("level", hasLineLevel ? "Line Level" : "Method Level"),
            ("cases", caseRows.ToString()),
            ("sections", caseSections.ToString()),
        ]));
    }

    private static string BuildCaseSection(int index, TraceSession session)
    {
        var root = session.Root;
        var lines = GetAllNodes(root).Where(node => node.Line > 0).ToList();
        var totals = new CaseTotals(
            session.Iterations,
            root.InclusiveNanoseconds,
            root.InclusiveBytes,
            lines.Select(line => line.ExclusiveNanoseconds).DefaultIfEmpty().Max(),
            lines.Select(line => (double)line.ExclusiveBytes).DefaultIfEmpty().Max());

        var treeRows = new StringBuilder();
        foreach (var node in root.Nodes.OrderByDescending(node => node.Ticks))
        {
            AppendTreeRows(treeRows, totals, node, 0);
        }

        return FillTemplate(Templates["caseSection"],
        [
            ("index", FormatNumber(index)),
            ("name", EncodeHtml(GetCaseName(session))),
            ("time", FormatExecutionTime(totals.TotalNanoseconds / totals.Iterations)),
            ("alloc", FormatAllocatedBytes(totals.TotalBytes / totals.Iterations)),
            ("iterations", FormatCount(totals.Iterations) + (Math.Abs(totals.Iterations - 1) < 0.0001 ? " iteration" : " iterations")),
            ("warmup", session.Warmup > 0 ? FormatCount(session.Warmup) + " warm-up" : "no warm-up"),
            ("rows", treeRows.ToString()),
        ]);
    }

    // A row for the node, then its executed lines in source order, then the calls it made, hottest first.
    private static void AppendTreeRows(StringBuilder treeRows, CaseTotals totals, TraceNode node, int depth, string lineCode = "")
    {
        if (node.Line > 0)
        {
            treeRows.Append(BuildTreeRow(totals, "l", depth, $"<i>{node.Line}</i>{lineCode}", node));
        }
        else if (node.IsExternal)
        {
            treeRows.Append(BuildTreeRow(totals, "x", depth, EncodeHtml(node.Name) + "<em>external</em>", node));
        }
        else
        {
            treeRows.Append(BuildTreeRow(totals, "m", depth, EncodeHtml(node.Name), node));
        }

        var lines = node.Nodes.Where(child => child.Line > 0).OrderBy(child => child.Line).ToList();
        if (lines.Count > 0)
        {
            var sourceLines = ReadSourceLines(node.SourceFile);
            var commonIndent = GetCommonIndent(sourceLines, lines);
            foreach (var line in lines)
            {
                AppendTreeRows(treeRows, totals, line, depth + 1, GetLineCode(sourceLines, line.Line, commonIndent));
            }
        }

        foreach (var call in node.Nodes.Where(child => child.Line == 0).OrderByDescending(child => child.Ticks))
        {
            AppendTreeRows(treeRows, totals, call, depth + 1);
        }
    }

    private static string BuildTreeRow(CaseTotals totals, string kind, int depth, string label, TraceNode node)
    {
        var share = CalculatePercent(node.InclusiveNanoseconds, totals.TotalNanoseconds);
        var isLine = kind == "l";
        return FillTemplate(Templates["treeRow"],
        [
            ("kind", kind),
            ("depth", FormatNumber(depth)),
            ("label", label),
            ("bar", share < 0.5 ? "" : $" style=\"--w:{FormatNumber(share)}%\""),
            ("share", FormatNumber(share, "0.0")),
            ("calls", FormatCount(node.Calls / totals.Iterations)),
            ("time", FormatExecutionTime(node.InclusiveNanoseconds / totals.Iterations)),
            ("selfHeat", isLine ? BuildHeatStyle(node.ExclusiveNanoseconds, totals.MaxLineSelfNanoseconds) : ""),
            ("self", FormatExecutionTime(node.ExclusiveNanoseconds / totals.Iterations)),
            ("alloc", FormatAllocatedBytes(node.InclusiveBytes / totals.Iterations)),
            ("allocHeat", isLine ? BuildHeatStyle(node.ExclusiveBytes, totals.MaxLineSelfBytes) : ""),
            ("selfAlloc", FormatAllocatedBytes(node.ExclusiveBytes / totals.Iterations)),
        ]);
    }

    private static string FillTemplate(string template, ReadOnlySpan<(string Key, string Value)> values)
    {
        foreach (var (key, value) in values)
        {
            template = template.Replace("{{" + key + "}}", value);
        }

        return template;
    }

    private static string ReadPageTemplate()
    {
        using var stream = typeof(HtmlReport).Assembly.GetManifestResourceStream(PageTemplateResource)
            ?? throw new InvalidOperationException(PageTemplateResource + " is not embedded.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static string EncodeHtml(string text)
    {
        return HtmlEncoder.Default.Encode(text).Replace("{", "&#123;");
    }

    private static IEnumerable<TraceNode> GetAllNodes(TraceNode node)
    {
        return node.Nodes.SelectMany(child => GetAllNodes(child).Prepend(child));
    }

    private static string GetCaseName(TraceSession session)
    {
        return session.Root.Nodes.Count > 0 ? session.Root.Nodes[0].Name : "trace";
    }

    private static string BuildHeatStyle(double value, double max)
    {
        var heat = max > 0 ? Math.Clamp(value / max, 0, 1) : 0;
        return heat < 0.005 ? "" : $" style=\"--h:{FormatNumber(heat, "0.##")}\"";
    }

    private static string[] ReadSourceLines(string? file)
    {
        return file is not null && File.Exists(file)
            ? [..File.ReadAllLines(file).Select(line => line.Replace("\t", "    "))]
            : [];
    }

    private static string GetLineCode(string[] sourceLines, int line, int commonIndent)
    {
        if (line > sourceLines.Length)
        {
            return "";
        }

        var text = sourceLines[line - 1];
        var indent = text.Length - text.TrimStart().Length;
        return EncodeHtml(text[Math.Min(commonIndent, indent)..].TrimEnd());
    }

    private static int GetCommonIndent(string[] sourceLines, List<TraceNode> lines)
    {
        var commonIndent = int.MaxValue;
        foreach (var line in lines.Select(node => node.Line))
        {
            if (line > sourceLines.Length)
            {
                continue;
            }

            var text = sourceLines[line - 1];
            var trimmed = text.TrimStart();
            if (trimmed.Length > 0 && trimmed[0] != '}')
            {
                commonIndent = Math.Min(commonIndent, text.Length - trimmed.Length);
            }
        }

        return commonIndent == int.MaxValue ? 0 : commonIndent;
    }

    private static string FormatNumber(double value, string format = "0")
    {
        return value.ToString(format, CultureInfo.InvariantCulture);
    }

    private static double CalculatePercent(double value, double total)
    {
        return total > 0 ? Math.Clamp(value / total * 100, 0, 100) : 0;
    }

    private static string FormatCount(double value) =>
        FormatNumber(value, Math.Abs(value - Math.Round(value)) < 0.0001 ? "0" : "0.##");

    private static string FormatExecutionTime(double nanoseconds)
    {
        nanoseconds = Math.Max(0, nanoseconds);
        var (value, unit) = nanoseconds switch
        {
            < 999.5 => (nanoseconds, " ns"),
            < 999_500 => (nanoseconds / 1_000, " μs"),
            < 999_500_000 => (nanoseconds / 1_000_000, " ms"),
            _ => (nanoseconds / 1_000_000_000, " s"),
        };

        var format = unit == " ns" ? "0" : value switch { < 9.995 => "0.00", < 99.95 => "0.0", _ => "0" };
        return FormatNumber(value, format) + unit;
    }

    private static string FormatAllocatedBytes(double bytes) => Math.Abs(bytes) switch
    {
        < 1024 => FormatNumber(bytes) + " B",
        < 1024 * 1024 => FormatNumber(bytes / 1024, "0.0") + " KB",
        _ => FormatNumber(bytes / (1024 * 1024), "0.0") + " MB",
    };
}
