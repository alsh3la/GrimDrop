# Transcript
An add-on for Grim: add it on the **Add-ons** page. It shows the words of a YouTube video or a subtitle file, with the times.
- **YouTube** (`YouTube.cs`): paste the address on its page, or press Ctrl + Alt + Y anywhere. This PC asks YouTube for the captions the video already has; the video isn't downloaded, and only its id is sent.
  YouTube has no open way to ask for captions, so the ways of its own apps and its page are tried in turn. When YouTube changes something, this is the file to look at. A video without captions, or one that needs a sign-in, can't be read.
- **Languages**: the one you chose the last time, else the one that's spoken in the video. Captions made by a person go before automatic ones. Automatic ones come in scraps, which are put together into longer lines.
- **Files** (`CaptionFile.cs`): SRT, VTT, SBV and TXT, also older Arabic ones that aren't UTF-8. The file isn't changed. It doesn't listen to videos or music.
- **With the words**: search them, press a line to open the video at that moment, copy them, or save them as SRT, VTT or text. The times can be left out of what is copied and saved as text.
- The names of the last 12 and your options are in `keep/transcript.json`, which goes along in a backup. The words aren't kept: they're read again.
- Tests: `dotnet run --project tests/transcript` (a pretend YouTube), and `-- real <address>` asks the real one.
