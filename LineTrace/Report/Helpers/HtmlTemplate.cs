namespace LineTrace.Report.Helpers;

internal static class HtmlTemplate
{
    public const string Head = """
        <!doctype html>
        <html lang="en">
        <head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <title>
        """;

    public const string Body = $$"""
         · LineTrace</title>
        <style>
        {{Css}}
        </style>
        </head>
        <body>
        <h1>
        """;

    public const string CasesHead = """
        <table class="cases"><thead><tr><th>Case</th><th>Time</th><th>Alloc</th><th>Iterations</th></tr></thead><tbody>

        """;

    public const string Notes = """
        </tbody></table>
        <ul class="notes">
        <li>Per-iteration averages, cold run included. Compare shares, not absolute times.</li>
        <li>Self excludes calls; Time and Alloc include them.</li>
        <li>Calls under 1% of the time and under 1% of the allocations are folded into "+ N more".</li>
        <li>Shading marks the hottest lines: blue for time, orange for allocations.</li>
        </ul>

        """;

    public const string TreeHead = """
        <div class="tree"><p class="th"><span>Method / line</span><span>Share</span><span>Calls</span><span>Time</span><span>Self</span><span>Alloc</span><span>Self alloc</span></p>

        """;

    public const string End = """
        </body>
        </html>

        """;

    private const string Css = """
        :root {
          --ink: #1a1a1a;
          --mute: #6b6b6b;
          --line: #e8e8e6;
          --tint: #f6f6f4;
          --bg: #fff;
          --method: #1f4e8c;
          --ext: #7a5ea8;
          --time: #2a78d6;
          --alloc: #eb6834;
          --mono: ui-monospace, SFMono-Regular, Menlo, Consolas, "DejaVu Sans Mono", monospace;
          color-scheme: light;
        }
        * { box-sizing: border-box; }
        body {
          max-width: 1240px;
          margin: 0 auto;
          padding: 48px 24px 96px;
          background: var(--bg);
          color: var(--ink);
          font: 15px/1.5 system-ui, -apple-system, "Segoe UI", sans-serif;
          font-variant-numeric: tabular-nums;
        }
        h1 { margin: 0; font-size: 28px; font-weight: 600; overflow-wrap: anywhere; }
        h2 { margin: 0; color: var(--method); font: 600 20px/1.3 var(--mono); overflow-wrap: anywhere; }
        a { color: var(--method); text-underline-offset: 3px; }
        .meta, .notes, th { color: var(--mute); font-size: 14px; }
        th { font-size: 13px; font-weight: 600; }
        p.meta { margin: 4px 0 0; }
        .notes { margin: 32px 0 0; padding-left: 18px; max-width: 84ch; }
        section { margin-top: 64px; scroll-margin-top: 24px; }

        /* Bars: a 3px meter under the value, width from --w, color from --c */
        b[style] {
          --c: var(--time);
          font-weight: 400;
          background:
            linear-gradient(var(--c), var(--c)) 0 100% / var(--w) 3px no-repeat,
            linear-gradient(var(--line), var(--line)) 0 100% / 100% 3px no-repeat;
        }
        .tree b { font-weight: 400; }
        b.a { --c: var(--alloc); }
        .x b { --c: var(--ext); }

        .cases { margin-top: 32px; border-collapse: collapse; }
        .cases th, .cases td { padding: 6px 0 6px 40px; border-bottom: 1px solid var(--line); text-align: right; }
        .cases :is(th, td):first-child { padding-left: 0; text-align: left; font-family: var(--mono); }
        .cases th:first-child { font-family: inherit; }
        .cases b { display: block; min-width: 7rem; padding-bottom: 3px; }

        .tree { margin-top: 20px; }
        .tree p {
          display: grid;
          grid-template-columns: minmax(16rem, 1fr) 6.5rem 5rem repeat(4, 5.5rem);
          gap: 12px;
          margin: 0;
          padding: 3px 0;
          border-bottom: 1px solid var(--line);
        }
        .tree p > * { text-align: right; }
        .tree p > :first-child {
          padding-left: calc(var(--d, 0) * 20px);
          text-align: left;
          font: 13.5px/1.5 var(--mono);
          white-space: pre-wrap;
          overflow-wrap: anywhere;
        }
        .tree .th { position: sticky; top: 0; z-index: 1; background: var(--bg); color: var(--mute); font-size: 13px; font-weight: 600; }
        .tree .th > :first-child { font: inherit; }
        .tree p:not(.th):hover { background: var(--tint); }

        .tree .m > :first-child { color: var(--method); font-weight: 600; }
        .l i { display: inline-block; min-width: 4ch; margin-right: 2ch; color: var(--mute); font-style: normal; text-align: right; }
        .x { opacity: .55; }
        .x:hover { opacity: 1; }
        .x > :first-child { color: var(--ext); }
        .x em { margin-left: 8px; padding: 0 5px; border: 1px solid currentColor; border-radius: 3px; font: 11px/1.4 system-ui, sans-serif; font-style: normal; }
        .f { color: var(--mute); }
        .tree .f > :first-child { font-style: italic; }
        .l > :nth-child(5)[style] { background: color-mix(in srgb, var(--time) calc(var(--h) * 45%), transparent); }
        .l > :nth-child(7)[style] { background: color-mix(in srgb, var(--alloc) calc(var(--h) * 45%), transparent); }
        """;
}
