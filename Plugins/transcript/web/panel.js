// Transcript in Spotlight's window: an address, and its words are read in Grim. Grim gives the box, the input and `grim`.
export default function (grim, box, input) {
  const looks = (text) => /youtu\.?be/i.test(text) || /^[\w-]{11}$/.test(text);
  let recent = [];

  function draw(problem = "") {
    box.innerHTML = problem ? `<div class="none tc-wrong" role="alert">${problem}</div>`
      : recent.length ? recent.map((r, n) => `<button type="button" class="tc-again" data-n="${n}"><b dir="auto">${grim.esc(r.title)}</b><span dir="auto">${grim.esc(r.about || "YouTube")}</span></button>`).join("")
      : '<div class="none">The words of the video open in Grim.</div>';
    grim.foot("Transcript", [["↵", "Read"], ["Ctrl O", "Open in Grim", grim.openPage]]);
  }

  function enter(text) {
    text = text.trim();
    if (!text) return;
    if (!looks(text)) { draw("That isn't the address of a YouTube video."); return; }
    grim.send("read", { url: text });
    input.value = "";
    grim.openPage();
  }

  box.addEventListener("click", (e) => {
    const r = recent[e.target.closest("[data-n]")?.dataset.n];
    if (r) { grim.send("again", { kind: r.kind, id: r.id }); grim.openPage(); }
  });
  return { enter, shown() { draw(); grim.send("show"); }, typed: () => draw(), message(m) { if (m.type === "all") { recent = m.recent.slice(0, 5); draw(); } } };
}
