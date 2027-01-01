using System.Text;

namespace Drop;

/// All bookmarks as one page of their own, to open and search in any browser. It loads nothing from the internet.
public static class BookmarkPage
{
    public static string Write(MarkFolder root)
    {
        var t = new StringBuilder("""
            <!doctype html>
            <html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><title>My bookmarks</title>
            <style>
            :root { color-scheme: dark light; --bg: light-dark(#f5f5f8, #08080c); --card: light-dark(#fff, #121219); --line: light-dark(#dddde6, #262632); --text: light-dark(#15151c, #ededf4); --dim: light-dark(#666677, #9a9aad); --on: light-dark(#5b3fe0, #a594ff); }
            body { margin: 0; padding: 28px clamp(14px, 3vw, 48px); background: var(--bg); color: var(--text); font: 15px/1.45 "Segoe UI", system-ui, sans-serif; }
            header { display: flex; flex-wrap: wrap; align-items: center; gap: 14px 24px; margin-bottom: 22px; }
            h1 { margin: 0; font-size: 26px; } #n { color: var(--dim); }
            input { flex: 1 1 260px; max-width: 520px; height: 42px; padding: 0 15px; border: 1px solid var(--line); border-radius: 12px; background: var(--card); color: inherit; font: inherit; }
            main { columns: 340px; column-gap: 16px; }
            section { break-inside: avoid-column; margin: 0 0 16px; padding: 14px 16px; border: 1px solid var(--line); border-radius: 14px; background: var(--card); }
            section.long { break-inside: auto; } h2 { margin: 0 0 8px; font-size: 15px; color: var(--on); }
            a { display: block; padding: 4px 0; color: inherit; text-decoration: none; overflow-wrap: anywhere; } a:hover { color: var(--on); } small { color: var(--dim); } [hidden] { display: none; }
            </style></head><body>
            <header><h1>My bookmarks</h1><input id="q" type="search" placeholder="Search" aria-label="Search" autofocus><span id="n"></span></header><main>

            """);
        Folder(t, root, "");
        return t.Append("""
            </main><script>
            const q = document.getElementById("q"), all = [...document.querySelectorAll("a")], cards = [...document.querySelectorAll("section")];
            const words = new Map(all.map((a) => [a, (a.textContent + " " + a.href + " " + a.parentElement.firstElementChild.textContent).toLowerCase()]));
            function look() {
              const w = q.value.toLowerCase().split(/\s+/).filter(Boolean); let n = 0;
              all.forEach((a) => { a.hidden = !w.every((x) => words.get(a).includes(x)); n += !a.hidden; });
              cards.forEach((c) => { c.hidden = ![...c.querySelectorAll("a")].some((a) => !a.hidden); });
              document.getElementById("n").textContent = n + (n === 1 ? " link" : " links");
            }
            q.oninput = look; look();
            </script></body></html>

            """).ToString();
    }

    private static void Folder(StringBuilder t, MarkFolder folder, string path)
    {
        // Only web pages: a script kept as a bookmark belongs in the browser.
        var links = folder.Inside.OfType<MarkLink>().Where(l => Uri.TryCreate(l.Url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https").ToList();
        if (links.Count > 0)
        {
            t.Append($"<section{(links.Count > 25 ? " class=\"long\"" : "")}><h2 dir=\"auto\">{BookmarkFile.Safe(path == "" ? "Not in a folder" : path)}</h2>\n");
            foreach (var l in links) t.Append($"<a href=\"{BookmarkFile.Safe(l.Url)}\" rel=\"noreferrer\" dir=\"auto\">{BookmarkFile.Safe(l.Title)} <small>{BookmarkFile.Safe(Tidy.Site(l.Url))}</small></a>\n");
            t.Append("</section>\n");
        }
        foreach (var f in folder.Inside.OfType<MarkFolder>()) Folder(t, f, path == "" ? f.Title : $"{path} / {f.Title}");
    }
}
