using System.Diagnostics;
using System.Text.Json.Nodes;

namespace Drop;

/// The Converter page (Web\js\convert.js).
///   C# → JS: {type:"convert"}, {type:"appNote"}
///   JS → C#: commands that begin with cv.
public sealed partial class WebBridge
{
    private bool _converterShown, _converterBusy;

    /// Files dropped on Grim are converted while this page is open, and sent everywhere else.
    public bool ConverterShown => _converterShown;

    public async void AddToConverter(List<string> paths)
    {
        try { if (await _window.Converter.AddAsync(paths) is { } left) Note(left); }
        catch (Exception ex) { Log.Quiet(ex); Note("Grim couldn't read these files."); }
    }

    private void PushConverter()
    {
        var c = _window.Converter;
        // Behind other pages only the dot in the sidebar needs to know.
        if (!_ready || !_converterShown && _converterBusy == c.Busy) return;
        _converterBusy = c.Busy;
        Post(new
        {
            type = "convert", busy = c.Busy, folder = c.Folder, ffmpeg = c.Ffmpeg.Ready, megabytes = ConvertFfmpeg.Megabytes, fetching = c.Fetching,
            choices = Enum.GetValues<ConvertKind>().ToDictionary(Name, k => { var x = c.Choice(k); return new { format = x.Format, quality = x.Quality, size = x.Size, oneFile = x.OneFile, formats = ConvertRules.Formats(k) }; }),
            items = c.Items.Select(i => new
            {
                id = i.Id, kind = Name(i.Kind), name = Path.GetFileName(i.Path), folder = Path.GetDirectoryName(i.Path), size = i.Size, state = i.State, progress = i.Progress, note = i.Note,
                result = i.Result is null ? null : Path.GetFileName(i.Result), resultSize = i.ResultSize,
            }),
        });
        static string Name(ConvertKind k) => k.ToString().ToLowerInvariant();
    }

    private async Task OnConvertAsync(string cmd, JsonNode? msg)
    {
        var c = _window.Converter;
        var item = c.Items.FirstOrDefault(i => i.Id == Int(msg, "id"));
        switch (cmd)
        {
            case "cvShow": _converterShown = Yes(msg, "on"); if (_converterShown) PushConverter(); break;
            case "cvPick": if (await _window.PickAnyFilesAsync() is { Count: > 0 } files) AddToConverter(files); break;
            case "cvRemove": c.Remove(Int(msg, "id")); break;
            case "cvClear": c.Clear(Yes(msg, "done")); break;
            case "cvAgain": c.Again(Int(msg, "id")); break;
            case "cvSet":
                if (Enum.TryParse<ConvertKind>(Str(msg, "kind"), ignoreCase: true, out var kind))
                    c.Choose(kind, new(Str(msg, "format"), Str(msg, "quality"), Int(msg, "size"), Yes(msg, "oneFile")));
                break;
            case "cvFolder": if (await _window.PickAnyFolderAsync() is { } folder) c.SetFolder(folder); break;
            case "cvBeside": c.SetFolder(null); break;
            case "cvStart": await c.RunAsync(); break;
            case "cvStop": c.Stop(); break;
            case "cvOpen":
                if (item?.Result is not { } made) break;
                if (File.Exists(made) || Directory.Exists(made)) Process.Start(new ProcessStartInfo(made) { UseShellExecute = true })?.Dispose();
                else Note("This file isn't there any more.");
                break;
            case "cvReveal":
                if (item?.Result is not { } place) break;
                if (File.Exists(place) || Directory.Exists(place)) Converter.Show(place);
                else Note("This file isn't there any more.");
                break;
        }
    }
}
