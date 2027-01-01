// What an add-on asks to do with the music (AddOnActions.cs): the music lives in this page. Each thing is answered in plain words.
"use strict";

const MU_DO_SONG = -6;
let muWaits = null;            // the search for a song that an answer waits for

const muPlain = (s) => String(s).toLowerCase().replace(/[\u064b-\u0652\u0640]/g, "").replace(/[أإآ]/g, "ا").replace(/ى/g, "ي").replace(/ة/g, "ه").replace(/[^\p{L}\p{N}]+/gu, " ").trim();
/** The thing with the name that was meant: the same, else one inside the other, else most words. */
function muMatch(list, name) {
  const want = muPlain(name), all = list.map((x) => ({ x, n: muPlain(x.name) })).filter((i) => i.n);
  if (!want) return null;
  const words = want.split(" ").filter((w) => !["playlist", "my", "the", "list", "قائمه", "قائمتي"].includes(w));
  return (all.find((i) => i.n === want) || all.find((i) => i.n.includes(want) || ` ${want} `.includes(` ${i.n} `)) || all.find((i) => words.length && words.every((w) => i.n.includes(w))))?.x || null;
}

function muDo(m) {
  const a = m.args, done = (text, failed = false, command) => send("addonMusicDid", { id: m.id, text, failed, command });
  const playing = ["pc", "party", "discord"].find((p) => muPlaying(muState(p)));
  const place = a.place || playing || ["party", "discord"].find((p) => muState(p).song) || "pc", s = muState(place), where = MU_PLACES[place].name;
  if (place !== "pc" && !s.on) { done(`The music bot for ${where} is off. Turn it on first with music_bot.`, true); return; }
  const now = () => (s.song ? `${s.paused ? "Paused" : "Playing"} in ${where}: ${s.song.title}${s.song.by ? ` (${s.song.by})` : ""}. ${s.queue.length} more in the queue. Volume ${s.volume}%.` : `Nothing plays in ${where}.`);
  switch (a.do) {
    case "what_is_playing": done(now()); return;
    case "volume": if (place === "party") done("", false, `vol ${a.volume}`); else { MU_DO[place].volume(a.volume); musicCame(place); done(`The volume in ${where} is ${a.volume}%.`); } return;
    case "play_playlist": {
      const bots = place === "party" ? mb?.state?.lists || [] : place === "discord" ? dmRoom()?.lists || [] : [];
      const bot = muMatch(bots, a.name), own = muMatch(mu.lists, a.name);
      if (place === "pc" && own) { muPlayList(own); done(`Playing “${own.name}”, ${own.songs.length} songs.`); }
      else if (place === "party" && bot) done("", false, `load ${bot.name}`);
      else if (place === "party" && own) { muToParty(own.songs, "add", own.name); done(`“${own.name}” goes to the party.`); }
      else if (place === "discord" && bot) { muAsk("list", { channel: dmRoom()?.channel || "0", id: bot.id }); done(`“${bot.name}” goes to Discord.`); }
      else {
        const all = [...new Set([...bots, ...(place === "discord" ? [] : mu.lists)].map((l) => l.name))];
        done(`There is no playlist called “${a.name}”. ${all.length ? `The playlists are: ${all.slice(0, 20).join(", ")}.` : "No playlists are saved yet; the Music page makes them."}`, true);
      }
      return;
    }
    case "play_song":
      if (place === "party") done("", false, `play ${a.name}`);
      else if (place === "discord") {
        const room = dmRoom();
        if (!room) { done("The bot isn't in a server with a voice channel yet.", true); return; }
        muAsk("play", { channel: room.channel, text: a.name });
        done(`The Discord bot looks for “${a.name}”.`);
      } else { muWaits = { name: a.name, done }; muQuestion(MU_DO_SONG, a.name); }
      return;
    case "stop": MU_DO[place].stop(); musicCame(place); done(`The music in ${where} is stopped.`); return;
    case "previous": if (place !== "pc") { done("The bots can't go back to the song before.", true); return; }
  }
  if (!s.song) { done(now(), true); return; }
  if (a.do === "previous") { MU_DO.pc.prev(); done("Back to the song before."); }
  else if (a.do === "next") {
    if (place === "pc" && !s.queue.length) { done("There is no next song.", true); return; }
    if (place === "party") done("", false, "skip"); else { MU_DO[place].next(); done(s.queue[0] ? `Skipped. Next: ${s.queue[0].title}.` : "Skipped."); }
  } else if ((a.do === "pause") === !!s.paused) done(s.paused ? "It was paused already." : "It plays already.");
  else if (place === "party") done("", false, a.do);
  else { MU_DO[place].pp(s); done(a.do === "pause" ? "Paused." : `Playing ${s.song.title}.`); }
}
function muDoSongs(m) {
  const w = muWaits;
  muWaits = null;
  if (!w) return;
  const f = [...m.rows.filter((x) => !x.cloud && !x.dir), ...drFind(w.name)][0];
  if (!f) { w.done(`No song like “${w.name}” is on this PC. The party and Discord bots can find any song online.`, true); return; }
  flpPlayNow(f);
  w.done(`Playing “${f.title || f.name}”${f.artist ? ` by ${f.artist}` : ""}.`);
}
