// Ask Grim in Spotlight's window. Grim gives the box, the input and `grim`.
import { avDraw, avListen, avTyped } from "./talk.js";
import { avSlash } from "./slash.js";

export default function (grim, box, input) {
  const { send } = grim;
  let view = { turns: [], ready: true, busy: false };
  let fresh = false, first = "";          // what was typed in the search waits until it's known how the talk is now
  const menu = document.createElement("div"), talk = document.createElement("div");
  box.append(menu, talk);
  const waits = () => view.turns.at(-1)?.steps.some((s) => s.state === "asks");

  function draw() {
    if (!view.turns.length) {
      talk.innerHTML = `<div class="none">${view.ready ? view.ai === false ? "For example: “Open Discord”, or /watch and the name of a show." : "For example: “Shut down my PC in 2 hours and play my Gym playlist”." : view.place === "looking" || view.place === "opening" ? "Looking for your AI…": 'Ask Grim needs an AI first. <button type="button" class="btn primary" data-choose>Choose one in Grim</button>'}</div>`;
      talk.talking = false;
    } else {
      if (!talk.talking) talk.replaceChildren();
      talk.talking = true;
      avDraw(talk, view, box.parentElement || box);
    }
    foot();
  }

  function foot() {
    grim.foot(`${view.model || ""}, on this PC`, view.busy ? [["Ctrl .", "Stop", () => send("stop")]]
      : [["↵", "Ask"], !input.value && ["/", "Commands", () => { input.value = "/"; slash.draw(); }], view.turns.length && ["Ctrl N", "New talk", () => send("clear")], ["Ctrl O", "Open in Grim", grim.openPage]].filter(Boolean));
  }

  function enter(text) {
    text = text.trim();
    if (!fresh) { first = text; return; }
    if (!text || view.busy || waits()) return;
    if (!view.ready && !text.startsWith("/")) { grim.openPage(); return; }
    send("ask", { text });
    input.value = "";
  }

  const slash = avSlash(input, menu, () => view.commands || [], enter, (open) => { talk.classList.toggle("hidden", open); foot(); });
  box.addEventListener("toggle", foot, true);                          // the window grows with what is opened
  box.addEventListener("click", (e) => { if (e.target.closest("[data-choose]")) grim.openPage(); });
  avListen(talk, send, () => view, () => input.focus());

  return {
    shown() { fresh = false; send("show"); draw(); slash.draw(); },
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
