// Ask Grim in Spotlight's window. Grim gives the box, the input and `grim`.
import { avDraw, avListen, avTyped } from "./talk.js";

export default function (grim, box, input) {
  const { send } = grim;
  let view = { turns: [], ready: true, busy: false };
  let fresh = false, first = "";          // what was typed in the search waits until it's known how the talk is now
  const waits = () => view.turns.at(-1)?.steps.some((s) => s.state === "asks");

  function draw() {
    if (!view.turns.length) {
      box.innerHTML = `<div class="none">${view.ready ? "For example: “Shut down my PC in 2 hours and play my Gym playlist”." : view.place === "looking" || view.place === "opening" ? "Looking for your AI…": 'Ask Grim needs an AI first. <button type="button" class="btn primary" data-choose>Choose one in Grim</button>'}</div>`;
      box.talking = false;
    } else {
      if (!box.talking) box.replaceChildren();
      box.talking = true;
      avDraw(box, view);
    }
    grim.foot(`${view.model || ""}, on this PC`, view.busy ? [["Ctrl .", "Stop", () => send("stop")]]
      : [["↵", "Ask"], view.turns.length && ["Ctrl N", "New talk", () => send("clear")], ["Ctrl O", "Open in Grim", grim.openPage]].filter(Boolean));
  }

  function enter(text) {
    text = text.trim();
    if (!fresh) { first = text; return; }
    if (!text || view.busy || waits()) return;
    if (!view.ready && !text.startsWith("/")) { grim.openPage(); return; }
    send("ask", { text });
    input.value = "";
  }

  box.addEventListener("click", (e) => { if (e.target.closest("[data-choose]")) grim.openPage(); });
  avListen(box, send, () => view, () => input.focus());

  return {
    shown() { fresh = false; send("show"); draw(); },
    message(m) {
      if (m.type !== "talk") return;
      [view, fresh] = [m, true];
      draw();
      if (first) { const text = first; first = ""; enter(text); }
    },
    enter,
    typed(text) { avTyped(text, send); },
    key(e) {
      const ctrl = e.ctrlKey && !e.shiftKey && !e.altKey;
      if (ctrl && e.key === ".") send("stop");
      else if (ctrl && e.key.toLowerCase() === "n") { if (!view.busy) send("clear"); }
      else return false;
      return true;
    },
  };
}
