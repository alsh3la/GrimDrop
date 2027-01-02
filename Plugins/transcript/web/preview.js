// What the page shows outside of Grim, for a look and for tests.
const said = ["Welcome back. Today we look at how the new map was made.", "The first thing you notice is the light: <b>every</b> street has its own.", "We walked through the city for three weeks and took photos.", "Then the map team built the centre by hand.", "أهلاً بكم من جديد، اليوم نتكلم عن الخريطة الجديدة.", "That part took the longest, because the map has no loading screens.", "Let me show you the harbour next.", "And that's it. Thank you for watching."];
export default [
  { type: "all", busy: false, problem: "", times: true, saveAs: "srt", recent: [
    { kind: "video", id: "aaaaaaaaaaa", title: "How the new map was made", about: "Studio Diary" }, { kind: "video", id: "bbbbbbbbbbb", title: "كيف تبني جهازك خطوة بخطوة <i>2027</i>", about: "قناة التقنية" }, { kind: "file", id: "C:\\Films\\a.srt", title: "A very long name of a film that goes on and on and on.1080p.BluRay.x264.srt", about: "File" }],
    doc: { key: 1, kind: "video", title: "How the new map was made <b>", about: "Studio Diary", timed: true, length: "12:04", lines: said.length, words: 71, track: "en", tracks: [{ id: "en", name: "English", auto: false }, { id: "ar", name: "Arabic", auto: false }, { id: "en.auto", name: "English", auto: true }] } },
  { type: "lines", key: 1, lines: said.map((text, n) => ({ at: `${Math.floor(n * 1.6)}:${String((n * 17) % 60).padStart(2, "0")}`, text })) },
];
