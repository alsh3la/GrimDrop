// What the page shows outside of Grim, for a look and for tests.
const row = (id, title, url, folder, over) => ({ id, title, url, folder, was: null, wasUrl: null, wasFolder: null, state: "ok", why: null, moved: null, saved: null, looked: false, others: [], leftOut: false, gone: false, copyOf: null, keepCopy: false, finding: false, ...over });
export default [
  { type: "all", busy: "", done: 0, total: 0, problem: "", newFolders: ["Games", "Design", "News", "أخبار"], options: { titles: true, barToo: false },
    ai: { model: "ollama:qwen3.5:9b", ready: true, keep: 10, inGames: false, loaded: null, fetching: null, progress: 0, problem: null, ollama: [{ id: "ollama:qwen3.5:9b", name: "qwen3.5:9b", gigabytes: 6.6, tools: true, tooBig: false }],
      models: [["qwen4", "Qwen 3.5 4B", 2.7], ["gemma12", "Gemma 4 12B", 7.1]].map(([id, name, gigabytes]) => ({ id, name, gigabytes, about: "", memory: 5, here: false, begun: 0 })) },
    file: { name: "bookmarks_1_1_27.html", links: 412, folders: 23, left: 371, copies: 29, noCopies: true, checkedAt: "1 Jan, 13:20", states: { ok: 322, moved: 18, dead: 34, unsure: 36, skipped: 2 }, dead: 22, saved: 15, moved: 18, sorted: 360, unsorted: 7, titles: 141, gone: 12, all: ["Bookmarks bar", "Bookmarks bar / Stuff", "Other bookmarks"] } },
  { type: "rows", tab: "all", words: "", from: 0, total: 412, rows: [
    row(1, "Figma", "https://www.figma.com/", "Design", { was: "(2) Home | Welcome to Figma!! <b>", wasFolder: "Bookmarks bar / Stuff" }),
    row(2, "Old Winamp skins", "https://skins.example.org/a/very/long/address/that/goes/on/and/on/and/on/and/on/and/on/index.html?with=some&more=words", "Other bookmarks", { state: "dead", why: "The page is gone", saved: "https://web.archive.org/web/2019/https://skins.example.org/",
      others: [{ title: "Winamp Skin Museum", url: "https://skins.webamp.org/", about: "Tens of thousands of skins to look through and try." }, { title: "متحف <i>السكنات</i>", url: "https://example.com/skins", about: "مجموعة كبيرة من السكنات القديمة" }] }),
    row(3, "أخبار التقنية", "http://news.example.com/ar", "أخبار", { state: "moved", why: "Has a new address at tech.example.com", moved: "https://tech.example.com/ar" }),
    row(4, "YouTube", "https://youtube.com", "Other bookmarks", { leftOut: true, copyOf: "Bookmarks bar" }),
    row(5, "Shop", "https://shop.example.com/login", "Other bookmarks", { state: "unsure", why: "The site doesn't let programs look", finding: true }) ] },
  { type: "trees", before: [["Bookmarks bar", 0, 12], ["Stuff", 1, 180], ["New folder (2)", 2, 7], ["Other bookmarks", 0, 213]].map(([name, depth, links]) => ({ name, depth, links })), after: [["Bookmarks bar", 0, 12], ["Design", 1, 61], ["Games", 1, 120], ["أخبار", 1, 40], ["Unsorted", 1, 7]].map(([name, depth, links]) => ({ name, depth, links })) },
];
