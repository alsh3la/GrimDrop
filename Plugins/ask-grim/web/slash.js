// What shows while a command is typed: everything that starts with "/", with the person's own websites first. The same on the page and in Spotlight's window.

const esc = (s) => String(s ?? "").replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));

/** `menu`: an empty element for the list. `commands()`: [{ name, about, more }], where `more` says what still has to be written after the name.
 *  `run(text)`: does it. `changed(open)`: the list opened, closed or has other rows. */
export function avSlash(input, menu, commands, run, changed = () => {}) {
  let rows = [], at = 0, was = null, off = false;
  menu.classList.add("av-slash", "hidden");
  menu.setAttribute("role", "listbox");
  menu.setAttribute("aria-label", "Commands");

  function draw() {
    const text = input.value, typed = /^\/([^\s/]*)$/.exec(text), after = /^\/([^\s/]+)\s/.exec(text);
    if (text !== was) { at = 0; off = false; }
    was = text;
    rows = off || !typed ? [] : commands().filter((c) => c.name.toLowerCase().startsWith(typed[1].toLowerCase()));
    at = Math.min(at, Math.max(0, rows.length - 1));
    const hint = !off && after && commands().find((c) => c.more && c.name === after[1].toLowerCase());
    menu.innerHTML = rows.map((c, i) => `<button type="button" role="option" tabindex="-1" class="av-cmd${i === at ? " on" : ""}" aria-selected="${i === at}" data-cmd="${i}"><b dir="auto">/${esc(c.name)}</b><span dir="auto">${esc(c.about)}</span></button>`).join("")
      + (hint ? `<div class="av-hint">${esc(hint.more)}</div>` : "");
    const open = rows.length > 0 || !!hint;
    menu.classList.toggle("hidden", !open);
    menu.querySelector(".on")?.scrollIntoView({ block: "nearest" });
    changed(open);
  }

  function choose(i) {
    const c = rows[i];
    if (!c) return;
    input.value = c.more ? `/${c.name} ` : "";
    draw();
    input.focus();
    if (!c.more) run(`/${c.name}`);
  }

  menu.addEventListener("mousedown", (e) => e.preventDefault());       // the box keeps the focus
  menu.addEventListener("click", (e) => { const b = e.target.closest("[data-cmd]"); if (b) choose(Number(b.dataset.cmd)); });
  input.addEventListener("input", () => { if (menu.isConnected) draw(); });
  // Before the box's own keys, which mean something else while the list is closed.
  input.addEventListener("keydown", (e) => {
    if (!menu.isConnected || menu.classList.contains("hidden") || !rows.length || e.isComposing) return;
    if (e.key === "ArrowDown" || e.key === "ArrowUp") { at = (at + (e.key === "ArrowDown" ? 1 : rows.length - 1)) % rows.length; draw(); }
    else if ((e.key === "Enter" && !e.shiftKey) || e.key === "Tab") choose(at);
    else if (e.key === "Escape") { off = true; draw(); }
    else return;
    e.preventDefault();
    e.stopImmediatePropagation();
  }, true);
  return { draw };
}
