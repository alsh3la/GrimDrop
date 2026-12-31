using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;
using Windows.ApplicationModel.DataTransfer;
using Windows.Devices.Enumeration;
using Windows.Networking;
using Windows.Networking.ServiceDiscovery.Dnssd;
using Windows.Networking.Sockets;

namespace Drop;

/// Sending and receiving files.
public sealed partial class DropSession
{
    // MARK: Sending

    public void Send(IEnumerable<string> paths)
    {
        var peers = _links.Keys.ToList();
        if (peers.Count == 0)
        {
            LastError = "No device is connected. Open Grim on the other device and wait for “Connected”.";
            return;
        }
        foreach (var path in paths) _ = SendPathAsync(path, peers);
    }

    /// Files go as they are; folders are zipped first and the temp zip is removed afterwards.
    private async Task SendPathAsync(string path, List<string> peers)
    {
        if (!Directory.Exists(path))
        {
            await Task.WhenAll(peers.Select(p => Enqueue(p, () => SendFileAsync(path, p))));
            return;
        }

        var tempDir = Path.Combine(Path.GetTempPath(), $"Drop-{Guid.NewGuid():N}");
        var zip = Path.Combine(tempDir, Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) + ".zip");
        try
        {
            Directory.CreateDirectory(tempDir);
            await Task.Run(() => ZipFile.CreateFromDirectory(path, zip, CompressionLevel.Fastest, includeBaseDirectory: true));
            await Task.WhenAll(peers.Select(p => Enqueue(p, () => SendFileAsync(zip, p))));
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
        }
    }

    /// Files to the same device go one after another.
    private Task Enqueue(string peer, Func<Task> job)
    {
        var previous = _sendQueues.GetValueOrDefault(peer) ?? Task.CompletedTask;
        var next = RunAfter(previous, job);
        _sendQueues[peer] = next;
        return next;

        static async Task RunAfter(Task previous, Func<Task> job)
        {
            try { await previous; } catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
            await job();
        }
    }

    private async Task SendFileAsync(string path, string peer)
    {
        long size = 0;
        try { size = new FileInfo(path).Length; } catch (Exception ignoredEx) { Log.Quiet(ignoredEx); }
        var transfer = new DropTransfer(Path.GetFileName(path), peer, sending: true, size) { FilePath = path };
        Transfers.Insert(0, transfer);
        _ = LoadThumbnailAsync(transfer, path);

        if (!_links.TryGetValue(peer, out var link)) { transfer.Fail("Not connected."); return; }

        FileStream file;
        try { file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, Wire.ChunkSize, useAsync: true); }
        catch (Exception ex) { transfer.Fail(ex is FileNotFoundException ? "File not found." : ex.Message); return; }

        try
        {
            await using (file)
                await Task.Run(() => StreamAsync(link, file, transfer));
            transfer.Complete();
        }
        catch (DropRejectedException ex)
        {
            transfer.Fail(ex.Message);                // the connection is still fine
        }
        catch (Exception ex)
        {
            transfer.Fail(transfer.Cancellation.IsCancellationRequested ? "Cancelled." : ex.Message);
            Detach(link, peer);
        }
    }

    /// Stops a transfer. The protocol has no cancel message, so the connection is closed (the other side
    /// discards the partial file) and opened again right away; paired devices reconnect silently.
    public void CancelTransfer(DropTransfer transfer)
    {
        if (!transfer.IsActive) return;
        transfer.Cancellation.Cancel();
        transfer.Fail("Cancelled.");
        if (_links.TryGetValue(transfer.Peer, out var link)) Detach(link, transfer.Peer);
        _ = ReconnectAsync(transfer.Peer);
    }

    private async Task ReconnectAsync(string name)
    {
        await Task.Delay(1000);
        if (!_links.ContainsKey(name) && _endpoints.ContainsKey(name)) Invite(Peer(name), automatic: true);
    }

    private static async Task LoadThumbnailAsync(DropTransfer transfer, string path)
    {
        if (await Thumbnails.ForFileAsync(path) is { } thumb) transfer.Thumbnail = thumb;
    }

    /// offer → ready/reject → data… → end(sha256) → done/failed
    private async Task StreamAsync(DropLink link, FileStream file, DropTransfer transfer)
    {
        var id = Guid.NewGuid().ToString();
        var size = file.Length;

        var offerReply = link.ExpectReply(id);
        await link.SendAsync(FrameKind.Offer, new WireHeader { Name = transfer.Name, Size = size, Id = id });
        var (answer, answerHeader) = await offerReply;
        if (answer != FrameKind.Ready) throw new DropRejectedException(answerHeader.Reason ?? "The other device refused the file.");

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[Wire.ChunkSize];
        long sent = 0;
        var clock = Stopwatch.StartNew();
        long lastReport = -1000;
        while (sent < size)
        {
            transfer.Cancellation.Token.ThrowIfCancellationRequested();
            var n = await file.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, size - sent)));
            if (n == 0) throw new EndOfStreamException("The file got shorter while sending.");
            hash.AppendData(buffer, 0, n);
            await link.SendDataAsync(buffer.AsMemory(0, n));
            sent += n;
            if (clock.ElapsedMilliseconds - lastReport >= 100)
            {
                lastReport = clock.ElapsedMilliseconds;
                var f = (double)sent / size;
                _ui.TryEnqueue(() => transfer.Report(f));
            }
        }

        var endReply = link.ExpectReply(id);
        await link.SendAsync(FrameKind.End, new WireHeader { Id = id, Sha = Convert.ToHexStringLower(hash.GetHashAndReset()) });
        var (result, resultHeader) = await endReply;
        if (result != FrameKind.Done) throw new DropRejectedException(resultHeader.Reason ?? "The other device couldn't save the file.");
    }

    // MARK: Receiving (background)

    private sealed class Incoming(string id, string name, long size, DropTransfer transfer, string part, FileStream file)
    {
        public string Id { get; } = id;
        public string Name { get; } = name;
        public long Size { get; } = size;
        public DropTransfer Transfer { get; } = transfer;
        public string Part { get; } = part;
        public FileStream File { get; } = file;
        public IncrementalHash Hash { get; } = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        public long Received { get; set; }
        public Stopwatch Clock { get; } = Stopwatch.StartNew();
        public long LastReport { get; set; } = -1000;
    }

    private async Task ReadLoopAsync(DropLink link, string peer)
    {
        Incoming? incoming = null;
        try
        {
            while (true)
            {
                var message = await link.ReadMessageAsync();
                switch (message.Kind)
                {
                    case FrameKind.Offer:
                    {
                        var h = message.Header;
                        if (incoming is not null || h.Id is not { Length: > 0 } id || h.Name is not { Length: > 0 } name
                            || h.Size is not long size || size < 0)
                            throw new InvalidDataException("Bad offer.");
                        incoming = await BeginReceivingAsync(link, id, name, size, peer);
                        break;
                    }

                    case FrameKind.Data:
                    {
                        if (incoming is null) throw new InvalidDataException("Unexpected data.");
                        incoming.Received += message.Data.Length;
                        if (incoming.Received > incoming.Size) throw new InvalidDataException("Too much data.");
                        await incoming.File.WriteAsync(message.Data);
                        incoming.Hash.AppendData(message.Data.Span);
                        if (incoming.Clock.ElapsedMilliseconds - incoming.LastReport >= 100)
                        {
                            incoming.LastReport = incoming.Clock.ElapsedMilliseconds;
                            var f = (double)incoming.Received / Math.Max(incoming.Size, 1);
                            var t = incoming.Transfer;
                            _ui.TryEnqueue(() => t.Report(f));
                        }
                        break;
                    }

                    case FrameKind.End:
                    {
                        if (incoming is null || message.Header.Id != incoming.Id) throw new InvalidDataException("Unexpected end.");
                        var file = incoming;
                        incoming = null;
                        await EndReceivingAsync(link, file, message.Header.Sha);
                        break;
                    }

                    case FrameKind.Clip:
                    {
                        if (message.Header.Text is not { } clipText) throw new InvalidDataException("Bad clip.");
                        var clipTs = message.Header.Ts;
                        _ui.TryEnqueue(() => ReceiveClip(clipText, peer, clipTs));
                        if (message.Header.Id is { } clipId) await link.SendAsync(FrameKind.Done, new WireHeader { Id = clipId });
                        break;
                    }

                    case FrameKind.Power:
                        await HandlePowerAsync(link, peer, message.Header);
                        break;

                    case FrameKind.Stats:
                        await HandleStatsAsync(link, message.Header);
                        break;

                    case FrameKind.Shot:
                        await HandleShotAsync(link, peer, message.Header);
                        break;

                    case FrameKind.Boost:
                        await HandleBoostAsync(link, message.Header);
                        break;

                    case FrameKind.List:
                        await HandleListAsync(link, message.Header);
                        break;

                    case FrameKind.Fetch:
                        await HandleFetchAsync(link, peer, message.Header);
                        break;

                    case FrameKind.Status:
                        if (message.Header.Phone is { } status) SetStatus(peer, status);
                        break;

                    case FrameKind.Mic:
                        await HandleMicAsync(link, peer, message.Header);
                        break;

                    case FrameKind.Countdowns:
                        await HandleCountdownsAsync(link, peer, message.Header);
                        break;

                    case FrameKind.Remote:
                        await HandleRemoteAsync(link, message.Header);
                        break;

                    case FrameKind.Audio:
                        Mic.Feed(peer, message.Data.Span);
                        break;

                    case FrameKind.Ready or FrameKind.Reject or FrameKind.Done or FrameKind.Failed:
                        if (message.Header.Id is { } replyId) link.Deliver(replyId, message.Kind, message.Header);
                        break;

                    default:
                        break;                                  // ping and anything unknown
                }
            }
        }
        catch (Exception ex)
        {
            if (incoming is not null)
            {
                await incoming.File.DisposeAsync();
                incoming.Hash.Dispose();
                TryDelete(incoming.Part);
                var t = incoming.Transfer;
                var message = ex.Message;
                _ui.TryEnqueue(() => t.Fail(message));
            }
        }
        _ui.TryEnqueue(() => Detach(link, peer));
    }

    private async Task<Incoming?> BeginReceivingAsync(DropLink link, string id, string name, long size, string peer)
    {
        Directory.CreateDirectory(ReceiveDirectory);
        if (!HasRoom(size))
        {
            await link.SendAsync(FrameKind.Reject, new WireHeader { Id = id, Reason = $"Not enough free space on {DeviceName}." });
            _ui.TryEnqueue(() =>
            {
                var t = new DropTransfer(name, peer, sending: false, size);
                Transfers.Insert(0, t);
                t.Fail("Not enough free space.");
            });
            return null;
        }

        var part = Path.Combine(ReceiveDirectory, $".drop-{Guid.NewGuid():N}.part");
        FileStream stream;
        try { stream = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true); }
        catch (Exception ex)
        {
            await link.SendAsync(FrameKind.Reject, new WireHeader { Id = id, Reason = $"{DeviceName} couldn't create the file: {ex.Message}" });
            return null;
        }

        var transfer = await OnUiAsync(() =>
        {
            var t = new DropTransfer(name, peer, sending: false, size);
            Transfers.Insert(0, t);
            return Task.FromResult(t);
        });
        await link.SendAsync(FrameKind.Ready, new WireHeader { Id = id });
        return new Incoming(id, name, size, transfer, part, stream);
    }

    private async Task EndReceivingAsync(DropLink link, Incoming file, string? sha)
    {
        await file.File.DisposeAsync();
        var digest = Convert.ToHexStringLower(file.Hash.GetHashAndReset());
        file.Hash.Dispose();

        string? failure = null;
        string? saved = null;
        if (file.Received != file.Size || !string.Equals(digest, sha, StringComparison.OrdinalIgnoreCase))
            failure = "The file was damaged in transit.";
        else
            try { saved = Store(file.Part, file.Name, ReceiveDirectory); }
            catch (Exception ex) { failure = ex.Message; }

        if (failure is not null)
        {
            TryDelete(file.Part);
            _ui.TryEnqueue(() => file.Transfer.Fail(failure));
            await link.SendAsync(FrameKind.Failed, new WireHeader { Id = file.Id, Reason = $"{DeviceName}: {failure}" });
        }
        else
        {
            _ui.TryEnqueue(() =>
            {
                file.Transfer.FilePath = saved;
                file.Transfer.Complete();
                _ = LoadThumbnailAsync(file.Transfer, saved!);
                FileReceived?.Invoke(saved!, file.Transfer.Peer);
            });
            await link.SendAsync(FrameKind.Done, new WireHeader { Id = file.Id });
        }
    }

    private bool HasRoom(long size)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(ReceiveDirectory));
            return root is null || new DriveInfo(root).AvailableFreeSpace > size + SpaceMargin;
        }
        catch { return true; }
    }

    /// Moves a received temp file into `dir`, never overwriting.
    private static string Store(string part, string rawName, string dir)
    {
        var name = rawName.Replace('\\', '/').Split('/').Last();
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '-');
        name = name.Trim().TrimEnd('.');
        if (name.Length == 0) name = "file";

        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        var dest = Path.Combine(dir, name);
        for (var n = 2; File.Exists(dest) || Directory.Exists(dest); n++)
            dest = Path.Combine(dir, $"{stem} {n}{ext}");
        File.Move(part, dest);
        return dest;
    }
}
