using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Vectorier.Services.IO;
using Vectorier.Services.Localization;
using Vectorier.ViewModels.Editor;

namespace Vectorier.Services.Collab;

/// <summary>What the join process shows and asks while it runs.</summary>
public interface ICollabJoinUi
{
    void Report(string text, double? fraction);

    Task<bool> AskAsync(string title, string message, string yes, string no);

    /// <summary>The shared level is about to open in a new editor window (the progress can close).</summary>
    void Finish();
}

public sealed partial class CollabSession
{
    /// <summary>
    /// Joins a host. In order: the host must accept (nothing is downloaded before that); the local copy of the project
    /// is found or created (never an unrelated project with the same name); it is compared with the host's files and
    /// only what differs is downloaded, verified and installed; then the host's level opens. Returns null when joined,
    /// otherwise why not.
    /// </summary>
    public async Task<string?> JoinAsync(CollabCode code, string userName, ICollabJoinUi ui, CancellationToken token)
    {
        if (IsActive)
            return Loc.T("You are already in a Live Collaboration session.");
        CollabConnection connection;
        ui.Report(Loc.F("Connecting to {0}…", $"{code.Host}:{code.Port}"), null);
        try
        {
            connection = await CollabConnection.ConnectAsync(code, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return Loc.T("Cancelled.");
        }
        catch (Exception ex)
        {
            return Loc.F("Could not reach the host at {0}.\n\nMake sure Radmin VPN is running on both computers and that you are in the same network as the host, and that the Session ID is the current one.\n\n{1}", $"{code.Host}:{code.Port}", ex.Message);
        }

        var inbox = connection.Inbox;
        connection.Start();
        connection.Send(new HelloMsg(CollabWire.Protocol, Convert.ToBase64String(code.Secret), SafeName(userName), null));

        async Task<(CollabMsg Message, byte[] Bytes)> NextAsync()
        {
            while (true)
            {
                if (!await inbox.WaitToReadAsync(token))
                    throw new CollabJoinException(Loc.T("The connection to the host was lost."));
                if (inbox.TryRead(out var item))
                {
                    if (item.Message is ClosedMsg closed)
                        throw new CollabJoinException(closed.Reason switch
                        {
                            "declined" => Loc.T("The host declined your request to join."),
                            "auth" => Loc.T("The Session ID is not valid anymore (the host may have restarted the session)."),
                            "version" => Loc.T("The host uses another version of Vectorier."),
                            "busy" => Loc.T("The session is full."),
                            "files" => Loc.T("The host could not read the project files."),
                            "stopped" => Loc.T("The host ended the session."),
                            _ => Loc.T("The host closed the connection."),
                        });
                    return item;
                }
            }
        }

        bool joined = false;
        try
        {
            // 1. The host's approval.
            AcceptedMsg? accepted = null;
            while (accepted == null)
            {
                var (message, _) = await NextAsync();
                if (message is PendingMsg)
                    ui.Report(Loc.T("Waiting for the host to accept…"), null);
                else if (message is AcceptedMsg a)
                    accepted = a;
            }
            if (!CollabProjectFiles.IsSafe("/", accepted.LevelPath) || !accepted.LevelPath.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                throw new CollabJoinException(Loc.T("The host sent an invalid level path."));

            // 2. This computer's copy of the project.
            ui.Report(Loc.T("Preparing the project…"), null);
            var resolution = await CollabProjectLink.ResolveAsync(accepted.ProjectName, accepted.ProjectKey);
            if (resolution.Problem != null)
                throw new CollabJoinException(resolution.Problem);
            string root = resolution.Root!;
            CollabProjectFiles.Recover(root);

            // The level comes from the live editor. Leave any local XML alone until the user saves.
            ui.Report(Loc.T("Checking the project files…"), null);
            var local = await CollabProjectFiles.BuildManifestAsync(root, accepted.LevelPath, token);
            var approvedDownloads = new HashSet<string>(StringComparer.Ordinal);
            var approvedRemovals = new HashSet<string>(StringComparer.Ordinal);
            var hostFiles = new Dictionary<string, ManifestEntry>(StringComparer.Ordinal);
            var reply = await NextAsync();
            List<LevelOp> snapshot;
            for (int attempt = 0; ; attempt++)
            {
                if (reply.Message is not ManifestMsg manifest)
                    throw new CollabJoinException(Loc.T("Expected a project file list from the host."));
                if (attempt >= 8)
                    throw new CollabJoinException(Loc.T("The project files keep changing or could not be read. Please try joining again."));

                hostFiles.Clear();
                foreach (var entry in manifest.Files)
                {
                    if (!CollabProjectFiles.IsSafe(root, entry.Path) || entry.Size < 0)
                        throw new CollabJoinException(Loc.F("The host listed an unsafe file path: {0}", entry.Path));
                    if (!string.Equals(entry.Path, accepted.LevelPath, StringComparison.OrdinalIgnoreCase))
                        hostFiles[entry.Path] = entry;
                }

                var download = hostFiles.Values.Where(e => !local.TryGetValue(e.Path, out var mine) || mine.Hash != e.Hash).ToList();
                var extra = local.Keys.Where(p => !hostFiles.ContainsKey(p)).ToList();
                if (download.Any(e => !approvedDownloads.Contains(e.Path)) || extra.Any(p => !approvedRemovals.Contains(p)))
                {
                    long bytes = download.Sum(e => e.Size);
                    string message = Loc.F("Your copy of \"{0}\" differs from the host's.", accepted.ProjectName) + "\n\n";
                    if (download.Count > 0)
                        message += Loc.F("{0} file(s) to download ({1}).", download.Count, CollabProjectFiles.FormatSize(bytes)) + "\n";
                    if (extra.Count > 0)
                        message += Loc.F("{0} file(s) the host does not have will be moved to a backup (.vectorier/collab/backup).", extra.Count) + "\n";
                    if (!await ui.AskAsync(Loc.T("Project Files"), message.TrimEnd(), Loc.T("Download and Join"), Loc.T("Cancel")))
                        throw new CollabJoinException(Loc.T("Cancelled."));
                    approvedDownloads.UnionWith(download.Select(e => e.Path));
                    approvedRemovals.UnionWith(extra);
                }

                // A revised list reuses files already verified in staging.
                using var stager = new CollabStager(root, "join", download);
                var missing = stager.Missing.ToList();
                if (missing.Count > 0)
                {
                    long total = missing.Sum(e => e.Size);
                    connection.Send(new FileRequestMsg(missing.Select(e => e.Path).ToList()));
                    while (!stager.IsComplete)
                    {
                        reply = await NextAsync();
                        if (reply.Message is ManifestMsg)
                            break;
                        if (reply.Message is not FileChunkMsg { Transfer: "join" } chunk)
                            throw new CollabJoinException(Loc.T("Unexpected data while downloading the project."));
                        stager.Write(chunk, reply.Bytes);
                        ui.Report(Loc.F("Downloading project files… {0} of {1}", CollabProjectFiles.FormatSize(stager.ReceivedBytes), CollabProjectFiles.FormatSize(total)),
                            total == 0 ? null : Math.Min(1, stager.ReceivedBytes / (double)total));
                    }
                    if (!stager.IsComplete)
                        continue;
                }

                connection.Send(new SyncedMsg());
                ui.Report(Loc.T("Loading the shared level…"), null);
                reply = await NextAsync();
                if (reply.Message is ManifestMsg)
                    continue;
                if (reply.Message is not LevelMsg level)
                    throw new CollabJoinException(Loc.T("Expected the shared level from the host."));
                token.ThrowIfCancellationRequested();
                snapshot = await Task.Run(() => CollabWire.Decompress(reply.Bytes), token);
                token.ThrowIfCancellationRequested();
                _sequence = level.Sequence;
                _resyncing = false;
                ui.Report(Loc.T("Installing the project files…"), null);
                if (stager.Completed.Count > 0 || extra.Count > 0)
                    CollabProjectFiles.Install(root, stager.Completed, extra);
                stager.Clean();
                break;
            }

            var project = resolution.Project!;
            ui.Report(Loc.T("Loading the shared level…"), null);
            var editor = new EditorViewModel(project, accepted.LevelName, null);
            while (editor.IsLoading)
                await Task.Delay(50, token);
            token.ThrowIfCancellationRequested();
            if (!connection.IsOpen)
                throw new CollabJoinException(Loc.T("The connection to the host was lost."));
            editor.Document.FilePath = VPath.Combine(project.Path, accepted.LevelPath);

            // From here on, messages go to the session.
            MyId = accepted.YourId;
            _pending.Clear();
            _nextBatch = 0;
            _connection = connection;
            Role = CollabRole.Participant;
            Code = code.ToString();
            AttachEditor(editor, root, accepted.LevelPath);
            LevelSync!.LoadSnapshot(snapshot);
            _files = new CollabFileSync(this, root, accepted.LevelPath, isHost: false, hostFiles);
            ui.Finish();
            AppServices.Shell.Show(editor);
            // Keep the same reader so edits arriving during the load stay in order.
            joined = true;
            _ = ReceiveHostAsync(connection);
            return null;
        }
        catch (CollabJoinException ex)
        {
            return ex.Message;
        }
        catch (OperationCanceledException)
        {
            return Loc.T("Cancelled.");
        }
        catch (Exception ex)
        {
            return Loc.F("Joining failed: {0}", ex.Message);
        }
        finally
        {
            if (!joined)
            {
                if (_connection == connection)
                {
                    _connection = null;
                    DetachEditor();
                    Role = CollabRole.None;
                    Code = null;
                }
                await connection.CloseWithAsync(new LeaveMsg());
            }
        }
    }

    private async Task ReceiveHostAsync(CollabConnection connection)
    {
        long start = Environment.TickCount64;
        await foreach (var item in connection.Inbox.ReadAllAsync())
        {
            if (_connection != connection)
                return;
            ParticipantReceive(item.Message, item.Bytes);
            if (Environment.TickCount64 - start >= 12)
            {
                await Task.Delay(1);
                start = Environment.TickCount64;
            }
        }
        if (_connection == connection)
            EndFromHost("lost");
    }

    private sealed class CollabJoinException(string message) : Exception(message);
}
