using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace Drop;

/// The music bot in a PlayStation party without the PlayStation App or an emulator: signs in as the bot's account, waits for an
/// invitation, joins, and sends what the bot plays. MusicBotLink.cs turns it on and off with the bot. Knows nothing about WinUI, so tests\party runs it.
public sealed class PartyBot : IDisposable
{
    public sealed record Room(string Id, string Title, string Members);
    /// State: off, waiting (for an invitation), joining, in, bad.
    public sealed record Look(string State, string Text, string RoomId, int Members, int Reached, IReadOnlyList<Room> Rooms);
    /// Someone in the party. Hears: the music gets to them. Me: the bot.
    public sealed record Person(string Id, string Name, string Platform, bool Hears, bool Me);
    private sealed class Options { public bool Auto { get; set; } = true; public string Follow { get; set; } = ""; public bool Wake { get; set; } }

    private readonly HttpClient _http;
    private readonly PartyHosts _hosts;
    private readonly PartySignIn _signIn;
    private readonly PartyApi _api;
    private readonly string _optionsFile;
    private readonly Func<string, IPartyMusic> _listen;
    private readonly TimeSpan _pace;
    private readonly HashSet<string> _done = [];             // parties it left or was taken out of: only back when asked
    private Options _options;
    private CancellationTokenSource? _stop;
    private Channel<JsonNode> _line = Channel.CreateUnbounded<JsonNode>();
    private volatile string _wanted = "";                    // a party chosen on the page
    private volatile bool _leave;

    public event Action? Changed;
    /// While Watched: who talks now (null: can't be told), each time that changes.
    public event Action<IReadOnlyList<string>?>? Talking;
    /// Someone's picture came (account, data: address).
    public event Action<string, string>? Picture;
    public IReadOnlyList<Person> People { get; private set; } = [];
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _pictures = new();
    public IReadOnlyDictionary<string, string> Pictures => _pictures;
    private volatile bool _watched;
    private volatile PartyVoice? _voice;
    /// The party page is open. Grim only measures voices then.
    public bool Watched { get => _watched; set { _watched = value; if (_voice is { } v) v.Watched = value; } }
    /// The checks on the page: name, ok/warn/bad/unknown, text.
    public event Action<string, string, string>? Check;
    public Look Now { get; private set; } = new("off", "", "", 0, 0, []);
    public bool SignedIn => _signIn.SignedIn;
    public string Name => _signIn.Name;
    /// Joins by itself when invited.
    public bool Auto { get => _options.Auto; set { _options.Auto = value; Save(); Nudge(); Changed?.Invoke(); } }

    /// A player whose open party it joins without an invitation. Empty: nobody's.
    public string Follow { get => _options.Follow; set { _options.Follow = value.Trim(); Save(); Nudge(); Changed?.Invoke(); } }
    /// Turns the music bot on when there's a party to join (see Watch).
    public bool Wake { get => _options.Wake; set { _options.Wake = value; Save(); Changed?.Invoke(); } }
    /// Someone in the party hears the bot.
    public bool Heard => Now is { State: "in", Reached: > 0 };

    /// `listen`: the music from the cable the bot plays into. `pace`: how often it looks around when nothing happens.
    public PartyBot(HttpClient http, PartyHosts hosts, PartySignIn signIn, string optionsFile, Func<string, IPartyMusic> listen, TimeSpan? pace = null)
    {
        (_http, _hosts, _signIn, _optionsFile, _listen, _pace) = (http, hosts, signIn, optionsFile, listen, pace ?? TimeSpan.FromSeconds(5));
        _api = new PartyApi(http, hosts, signIn.KeyAsync);
        try { _options = File.Exists(optionsFile) ? JsonSerializer.Deserialize<Options>(File.ReadAllText(optionsFile)) ?? new() : new(); }
        catch (Exception ex) { Log.Quiet(ex); _options = new(); }
    }

    private void Save() { try { File.WriteAllText(_optionsFile, JsonSerializer.Serialize(_options)); } catch (Exception ex) { Log.Quiet(ex); } }

    // ---- the account ------------------------------------------------------------------------------------------

    /// Throws a PartyException while Sony isn't done (two-step verification comes after the cookie).
    public async Task SignInAsync(string npsso, CancellationToken ct = default)
    {
        await _signIn.SignInAsync(npsso, ct);
        try { _signIn.SetName(await _api.NameAsync(_signIn.AccountId, ct)); } catch (Exception ex) when (ex is PartyException or HttpRequestException) { Log.Quiet(ex); }
        Log.Info("party", "signed in");
        Changed?.Invoke();
    }

    public async Task SignOutAsync()
    {
        var on = _stop is { IsCancellationRequested: false };
        await StopAsync();
        _signIn.SignOut();
        if (on) Start(_output);                              // waits for someone to sign in
        Changed?.Invoke();
    }

    // ---- on, off, and what the page asks ----------------------------------------------------------------------

    private Task _running = Task.CompletedTask;
    private string _output = "";

    public void Start(string output)
    {
        if (_stop is { IsCancellationRequested: false }) return;
        (_stop, _output) = (new CancellationTokenSource(), output);
        _line = Channel.CreateUnbounded<JsonNode>();
        lock (_done) _done.Clear();
        (_wanted, _leave) = ("", false);
        var (ct, before) = (_stop.Token, _running);
        _running = Task.Run(async () => { await before; await RunAsync(output, ct); });
    }

    /// Leaves the party.
    public async Task StopAsync()
    {
        if (_stop is not { } stop) return;
        _stopped = true;
        stop.Cancel();
        await _running;
    }

    // ---- while the bot is off ---------------------------------------------------------------------------------

    private readonly CancellationTokenSource _closing = new();
    private volatile bool _stopped;                          // it was just turned off: the parties of now don't turn it on again

    /// Looks for a party now and then while the bot is off, and calls `turnOn` when there's one. `may`: whether this PC could start it.
    /// Two or three short questions each half minute; no line to PlayStation stays open.
    public void Watch(Func<bool> may, Action turnOn) => _ = Task.Run(async () =>
    {
        var old = new HashSet<string>();
        try
        {
            for (; ; await Task.Delay(_pace * 6, _closing.Token))
                try
                {
                    if (!Wake || !(Auto || Follow.Length > 0) || !_signIn.SignedIn || _stop is { IsCancellationRequested: false } || !_running.IsCompleted || !may()) continue;
                    var open = Auto ? await _api.OpenAsync(_signIn.AccountId, _signIn.Device, _closing.Token) : [];
                    if (Follow.Length > 0 && await _api.FriendsAsync(Follow, _closing.Token) is { } theirs) open.Add(theirs);
                    if (_stopped) { _stopped = false; old = [.. open.Select(r => r.Id)]; continue; }
                    old.IntersectWith(open.Select(r => r.Id));
                    if (open.All(r => old.Contains(r.Id)) || _stop is { IsCancellationRequested: false }) continue;
                    Log.Info("party", "there's a party: turning the bot on");
                    _stopped = true;                         // also when it doesn't start: once is enough for one party
                    turnOn();
                }
                catch (Exception ex) when (!_closing.IsCancellationRequested) { Log.Quiet(ex); }
        }
        catch (OperationCanceledException) { }
    });

    public void Join(string id) { _wanted = id; Nudge(); }
    public void Leave() { _leave = true; Nudge(); }
    private void Nudge() => _line.Writer.TryWrite(new JsonObject());

    private IReadOnlyList<Person> _shown = [];

    /// Looks at who talks, five times a second, as long as this voice is in the party.
    private async Task TellTalkingAsync(PartyVoice voice)
    {
        IReadOnlyList<string>? was = [];
        for (; _voice == voice; await Task.Delay(200))
        {
            if (!_watched) { was = []; await Task.Delay(800); continue; }
            var now = voice.Talking;
            if (now is null == was is null && (now is null || now.SequenceEqual(was!))) continue;
            Talking?.Invoke(was = now);
        }
    }

    private async Task GetPicturesAsync(IReadOnlyList<PartyMember> members, CancellationToken ct)
    {
        foreach (var m in members)
        {
            if (m.Account.Length == 0 || !_pictures.TryAdd(m.Account, "")) continue;
            try { if (await _api.PictureAsync(m.Account, ct) is { Length: > 0 } p) { _pictures[m.Account] = p; Picture?.Invoke(m.Account, p); } }
            catch (Exception ex) when (!ct.IsCancellationRequested) { Log.Quiet(ex); }
            catch (OperationCanceledException) { _pictures.TryRemove(m.Account, out _); return; }
        }
    }

    private void Show(string state, string text, PartyRoom? room = null, int reached = 0, IReadOnlyList<Room>? rooms = null)
    {
        People = state == "in" && room is not null && _voice is { } voice
            ? [.. room.Members.Where(m => m.Account.Length > 0).DistinctBy(m => m.Account).Select(m => new Person(m.Account, m.Name, m.Platform, voice.Reaches(m.Account), m.Account == _signIn.AccountId)).OrderByDescending(p => p.Me)] : [];
        var same = People.SequenceEqual(_shown);
        _shown = People;
        var now = new Look(state, text, room?.Id ?? "", room?.Members.Count ?? 0, reached, rooms ?? []);
        if (now with { Rooms = [] } == Now with { Rooms = [] } && now.Rooms.SequenceEqual(Now.Rooms) && same) return;
        Now = now;
        Check?.Invoke("psapp", state switch { "in" => reached > 0 ? "ok" : "warn", "bad" => "bad", "off" => "unknown", _ => "warn" }, text);
        Changed?.Invoke();
    }

    private readonly Dictionary<string, string> _said = [];

    /// For the stutter check on the page: this PC's side of the party, and the way to the others.
    private void Sound(IPartyMusic music, PartyVoice? voice, PartyRoom? room)
    {
        var gaps = music.Gaps;
        Say("cable", gaps == 0 ? "ok" : gaps > 2 ? "bad" : "warn", gaps == 0 ? "The music gets to the party on time" : $"{(gaps == 1 ? "1 hole" : $"{gaps} holes")} in the music in 10 minutes");
        if (voice is null || room is null) Say("line", "unknown", "Shows when the bot is in a party");
        else if (voice.Worst is not { } w) Say("line", voice.Reached > 0 ? "ok" : "unknown", voice.OnRelay ? "Through Sony's relay" : voice.Reached > 0 ? "Connected. The others' apps don't say how well they hear it" : "Nobody is connected yet");
        else
        {
            var (name, percent) = (room.Members.FirstOrDefault(m => m.Account == w.Who)?.Name ?? "someone", (int)Math.Round(w.Lost * 100));
            Say("line", percent < 3 ? "ok" : percent < 10 ? "warn" : "bad", percent < 1 ? "Everything gets there" : $"{percent}% of the sound is lost on the way to {name}");
        }

        void Say(string check, string state, string text)
        {
            if (_said.GetValueOrDefault(check) == state + text) return;
            _said[check] = state + text;
            Check?.Invoke(check, state, text);
        }
    }

    // ---- the loop ---------------------------------------------------------------------------------------------

    private async Task RunAsync(string output, CancellationToken ct)
    {
        _said.Clear();
        IPartyMusic? music = null;
        PartyPush? push = null;
        PartyVoice? voice = null;
        PartyRoom? room = null;
        var dropped = false;                                 // PlayStation's line broke: being out of the party isn't someone's wish then
        var tries = 0;
        DateTime looked = default, asked = default;
        var lost = false;

        async Task OutAsync(bool tell)
        {
            var (v, r) = (voice, room);
            (voice, room, _voice) = (null, null, null);
            if (v is not null) await v.DisposeAsync();
            if (!tell || r is null) return;
            using var soon = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try { await _api.LeaveAsync(r.Id, soon.Token); } catch (Exception ex) { Log.Quiet(ex); }
        }

        Show("waiting", "Connecting to PlayStation…");
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (music is null)
                {
                    try { music = _listen(output); }
                    catch (PartyException ex) { Check?.Invoke("mic", "bad", ex.Message); throw; }
                    lost = false;
                    if (music is PartyCable cable) cable.Lost += () => { lost = true; Nudge(); };
                    Check?.Invoke("mic", "ok", PartyCable.EndOf(output));
                }
                var key = await _signIn.KeyAsync(ct);
                if (push is { Open: false }) { await push.DisposeAsync(); push = null; dropped = true; }
                if (push is null) { push = await PartyPush.OpenAsync(_http, _hosts, key, _line.Writer, ct); looked = default; }
                await push.RenewAsync(key, _signIn.AccountId, ct);

                if (_leave || lost)
                {
                    if (_leave && room is not null) lock (_done) _done.Add(room.Id);
                    await OutAsync(true);
                    _leave = false;
                    looked = default;
                    if (lost) { music.Dispose(); music = null; continue; }
                }

                var changed = false;
                while (_line.Reader.TryRead(out var said))
                    if (voice is null) changed |= said["dataType"] is not null || said.AsObject().Count == 0;
                    else if (said.AsObject().Count == 0) changed = true;
                    else changed |= await voice.HearAsync(said, ct);

                if (room is null || _wanted.Length > 0 && _wanted != room.Id)
                {
                    if (changed || DateTime.UtcNow - looked >= _pace * 2 || _wanted.Length > 0)
                    {
                        looked = DateTime.UtcNow;
                        var wanted = Interlocked.Exchange(ref _wanted!, "");
                        var open = await _api.OpenAsync(_signIn.AccountId, _signIn.Device, ct);
                        HashSet<string> done;
                        lock (_done) done = [.. _done];
                        var next = wanted.Length > 0 ? open.FirstOrDefault(r => r.Id == wanted)
                            : Auto ? open.FirstOrDefault(r => !done.Contains(r.Id)) : null;
                        if (next is null && room is null && wanted.Length == 0 && Follow is { Length: > 0 } player && DateTime.UtcNow - asked >= _pace * 4)
                        {
                            asked = DateTime.UtcNow;
                            try { if (await _api.FriendsAsync(player, ct) is { } theirs && !done.Contains(theirs.Id)) next = theirs; }
                            catch (PartyException ex) when (!ex.SignedOut) { Log.Quiet(ex); }       // invitations go on without it
                        }
                        if (next is not null)
                        {
                            await OutAsync(true);
                            Show("joining", $"Joining {next.Title}…", next);
                            // still in it from before Grim was closed: a fresh start, so the others' apps connect again
                            if (next.Members.Any(m => m.Account == _signIn.AccountId)) await _api.LeaveAsync(next.Id, ct);
                            try { await _api.JoinAsync(next.Id, ct); }
                            catch (PartyException) { lock (_done) _done.Add(next.Id); throw; }
                            Log.Info("party", "joined a party");
                            dropped = false;
                            room = next;
                            voice = new PartyVoice(_api, _hosts, next.Id, _signIn.AccountId, music) { Watched = _watched };
                            _voice = voice;
                            _ = TellTalkingAsync(voice);
                            lock (_done) _done.Remove(next.Id);
                            changed = true;
                        }
                        else if (room is null)
                            Show("waiting", open.Count > 0 ? "Choose a party to join" : Follow.Length > 0 ? $"Waiting for {Follow}'s open party, or an invitation" : $"Invite {(Name.Length > 0 ? Name : "the bot's account")} to your party",
                                rooms: [.. open.Select(r => new Room(r.Id, r.Title, string.Join(", ", r.Members.Select(m => m.Name))))]);
                    }
                }
                if (room is not null && voice is not null)
                {
                    if (changed || DateTime.UtcNow - looked >= _pace)
                    {
                        looked = DateTime.UtcNow;
                        var now = await _api.RoomAsync(room.Id, ct);
                        if (now is null || now.Members.All(m => m.Account != _signIn.AccountId))
                        {
                            await Task.Delay(TimeSpan.FromSeconds(1), ct);                          // a broken line shows a moment later
                            dropped |= !push.Open;
                            if (now is not null && !dropped) lock (_done) _done.Add(room.Id);        // someone removed the bot
                            Log.Info("party", now is null ? "the party ended" : "no longer in the party");
                            await OutAsync(false);
                            looked = default;
                            dropped = false;
                            continue;
                        }
                        room = now;
                    }
                    await voice.UpdateAsync(room.Members, ct);
                    if (room.Members.Any(m => m.Account.Length > 0 && !_pictures.ContainsKey(m.Account))) _ = GetPicturesAsync(room.Members, ct);
                    var (others, reached) = (room.Members.Count - 1, voice.Reached);
                    Show("in", others == 0 ? $"In {room.Title}, alone" : reached == 0 ? $"In {room.Title}, connecting the sound…"
                        : $"In {room.Title}. {(reached >= others ? "Everyone hears" : $"{reached} of {others} hear")} the music{(voice.OnRelay ? " (through Sony's relay)" : "")}", room, reached);
                }
                tries = 0;
                Sound(music, voice, room);
                using var pause = CancellationTokenSource.CreateLinkedTokenSource(ct);
                pause.CancelAfter(room is not null && voice!.Reached < room.Members.Count - 1 ? TimeSpan.FromSeconds(1) : _pace);
                try { await _line.Reader.WaitToReadAsync(pause.Token); } catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                Log.Quiet(ex);
                var signedOut = !_signIn.SignedIn;
                if (signedOut)
                {
                    await OutAsync(false);
                    if (push is not null) await push.DisposeAsync();
                    push = null;
                }
                Show("bad", ex is PartyException ? ex.Message : "PlayStation can't be reached. Trying again…", room);
                // the music goes on where it's connected; only the asking waits
                try { await Task.Delay(signedOut ? TimeSpan.FromSeconds(3) : _pace * Math.Min(12, ++tries), ct); } catch (OperationCanceledException) { break; }
            }
        }
        await OutAsync(true);
        if (push is not null) await push.DisposeAsync();
        music?.Dispose();
        Show("off", "");
    }

    public void Dispose()
    {
        _closing.Cancel();
        // Grim is closing: say goodbye to the party, but don't wait long for it.
        try { Task.Run(StopAsync).Wait(TimeSpan.FromSeconds(6)); } catch (Exception ex) { Log.Quiet(ex); }
    }
}
