using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace Vectorier.Services.Collab;

// ================= MESSAGES ================= //
// Every message is a small JSON object ("t" says which one) followed by optional raw bytes (level snapshots, file
// chunks). Participants talk only to the host; the host checks each request and forwards what others need.

[JsonPolymorphic(TypeDiscriminatorPropertyName = "t")]
[JsonDerivedType(typeof(HelloMsg), "hello")]
[JsonDerivedType(typeof(PendingMsg), "pending")]
[JsonDerivedType(typeof(AcceptedMsg), "accepted")]
[JsonDerivedType(typeof(ClosedMsg), "closed")]
[JsonDerivedType(typeof(LeaveMsg), "leave")]
[JsonDerivedType(typeof(UsersMsg), "users")]
[JsonDerivedType(typeof(PingMsg), "ping")]
[JsonDerivedType(typeof(ManifestMsg), "manifest")]
[JsonDerivedType(typeof(FileRequestMsg), "fileRequest")]
[JsonDerivedType(typeof(FileChunkMsg), "fileChunk")]
[JsonDerivedType(typeof(SyncedMsg), "synced")]
[JsonDerivedType(typeof(LevelMsg), "level")]
[JsonDerivedType(typeof(ResyncMsg), "resync")]
[JsonDerivedType(typeof(OpsMsg), "ops")]
[JsonDerivedType(typeof(PresenceMsg), "presence")]
[JsonDerivedType(typeof(FilesChangedMsg), "filesChanged")]
[JsonDerivedType(typeof(ChangeRequestMsg), "changeRequest")]
[JsonDerivedType(typeof(ChangeDecisionMsg), "changeDecision")]
[JsonDerivedType(typeof(NoticeMsg), "notice")]
public abstract record CollabMsg;

/// <summary>Participant → host, first message: the secret from the Session ID proves they were given it.</summary>
public sealed record HelloMsg(int Protocol, string Secret, string UserName, string? ProjectKey) : CollabMsg;

/// <summary>Host → participant: waiting for the host to accept.</summary>
public sealed record PendingMsg : CollabMsg;

/// <summary>Host → participant: accepted. Which project and level are shared, and who the participant is.</summary>
public sealed record AcceptedMsg(int YourId, string ProjectName, string ProjectKey, string LevelName, string LevelPath) : CollabMsg;

/// <summary>Either way: the connection ends. Reason: declined, stopped, kicked, auth, busy, version, left.</summary>
public sealed record ClosedMsg(string Reason) : CollabMsg;

public sealed record LeaveMsg : CollabMsg;

public sealed record CollabUser(int Id, string Name, uint Color, bool IsHost);

public sealed record UsersMsg(List<CollabUser> Users) : CollabMsg;

public sealed record PingMsg : CollabMsg;

/// <summary>A project file: path relative to the project folder ('/' separated), size and SHA-256 (hex).</summary>
public sealed record ManifestEntry(string Path, long Size, string Hash);

/// <summary>Host → participant: every file of the shared project (the .vectorier cache folder is never included).</summary>
public sealed record ManifestMsg(List<ManifestEntry> Files) : CollabMsg;

/// <summary>Participant → host: send me these files (only ones in the manifest are served).</summary>
public sealed record FileRequestMsg(List<string> Paths, string? Transfer = null) : CollabMsg;

/// <summary>A piece of a file (bytes follow). Transfer: which batch it belongs to (a download or a change request).</summary>
public sealed record FileChunkMsg(string Transfer, string Path, long Offset, long Size, string Hash) : CollabMsg;

/// <summary>Participant → host: the project matches; ready for the level.</summary>
public sealed record SyncedMsg : CollabMsg;

/// <summary>Host → participant: the whole shared level (bytes follow), and the order number it is at.</summary>
public sealed record LevelMsg(long Sequence, long ConfirmedBatch = 0) : CollabMsg;

/// <summary>Participant missed a sequence number and needs the current level.</summary>
public sealed record ResyncMsg : CollabMsg;

/// <summary>
/// Level edits. From a participant: its own changes (Batch numbers its batches). From the host: changes in their final
/// order (Sequence), with who made them (Author) and, for the author, which of its batches this was.
/// </summary>
public sealed record OpsMsg(List<LevelOp> Ops, long Sequence, int Author, long Batch) : CollabMsg;

/// <summary>Where someone is looking, what they have selected, and which hierarchies their Dynamic Editor holds.</summary>
public sealed record PresenceMsg(int User, double X, double Y, List<long> Selection, List<long> DynamicRoots) : CollabMsg;

/// <summary>Host → participants: project files changed (they download the changed ones, delete the removed ones).</summary>
public sealed record FilesChangedMsg(List<ManifestEntry> Changed, List<string> Removed) : CollabMsg;

/// <summary>
/// Participant → host: asks to add / replace / remove project files (the added files follow as chunks with the same
/// Id). Host → participant: the same message tells the participant which request is meant when it is decided.
/// </summary>
public sealed record ChangeRequestMsg(string Id, List<ManifestEntry> Changed, List<string> Removed) : CollabMsg;

public sealed record ChangeDecisionMsg(string Id, bool Approved, string? Reason) : CollabMsg;

/// <summary>A line of information shown to the user (sync failures, refused requests...).</summary>
public sealed record NoticeMsg(string Text, string? FailedTransfer = null) : CollabMsg;

// ================= LEVEL OPERATIONS ================= //

/// <summary>
/// One change to the shared level, about one element identified by its collaboration id:
/// "insert" adds a new element, "set" updates or restores it (Xml = the element without its children, Parent / Index = where it sits),
/// "remove" deletes it with everything inside, "settings" replaces the level settings (Xml).
/// </summary>
public sealed record LevelOp(string Kind, long Id, long Parent, int Index, string? Xml);

[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(CollabMsg))]
[JsonSerializable(typeof(List<LevelOp>))]
internal partial class CollabJsonContext : JsonSerializerContext
{
}

// ================= FRAMING ================= //

/// <summary>Length-prefixed frames: [JSON length][bytes length][JSON][bytes], with size limits against abuse.</summary>
public static class CollabWire
{
    // 4: the shared level comes only from snapshots. A join can receive a revised manifest.
    public const int Protocol = 4;
    public const int MaxJson = 4 * 1024 * 1024;
    public const int MaxBytes = 32 * 1024 * 1024;

    internal static byte[] Compress(List<LevelOp> ops)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest))
            JsonSerializer.Serialize(gzip, ops, CollabJsonContext.Default.ListLevelOp);
        return output.ToArray();
    }

    internal static List<LevelOp> Decompress(byte[] bytes)
    {
        using var input = new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress);
        using var limited = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            limited.Write(buffer, 0, read);
            if (limited.Length > 512L * 1024 * 1024)
                throw new InvalidDataException("Level data too large.");
        }
        limited.Position = 0;
        return JsonSerializer.Deserialize(limited, CollabJsonContext.Default.ListLevelOp) ?? new List<LevelOp>();
    }

    public static byte[] Pack(CollabMsg message, ReadOnlySpan<byte> bytes)
    {
        if (message is OpsMsg edits && (edits.Ops.Count > 3 || edits.Ops.Exists(op => op.Xml?.Length > 512)))
        {
            bytes = Compress(edits.Ops);
            message = edits with { Ops = [] };
        }
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(message, CollabJsonContext.Default.CollabMsg);
        if (json.Length > MaxJson || bytes.Length > MaxBytes)
            throw new InvalidOperationException("Collaboration message too large.");
        var frame = new byte[8 + json.Length + bytes.Length];
        BinaryPrimitives.WriteInt32BigEndian(frame, json.Length);
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(4), bytes.Length);
        json.CopyTo(frame, 8);
        bytes.CopyTo(frame.AsSpan(8 + json.Length));
        return frame;
    }

    /// <summary>Reads one frame; null at the end of the stream.</summary>
    public static async Task<(CollabMsg Message, byte[] Bytes)?> ReadAsync(Stream stream, CancellationToken token, Action? progress = null)
    {
        var header = new byte[8];
        if (!await ReadExactAsync(stream, header, token, progress))
            return null;
        int jsonLength = BinaryPrimitives.ReadInt32BigEndian(header);
        int byteLength = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(4));
        if (jsonLength <= 0 || jsonLength > MaxJson || byteLength < 0 || byteLength > MaxBytes)
            throw new InvalidDataException("Invalid collaboration frame.");
        var json = new byte[jsonLength];
        if (!await ReadExactAsync(stream, json, token, progress))
            return null;
        var bytes = byteLength == 0 ? Array.Empty<byte>() : new byte[byteLength];
        if (byteLength > 0 && !await ReadExactAsync(stream, bytes, token, progress))
            return null;
        var message = JsonSerializer.Deserialize(json, CollabJsonContext.Default.CollabMsg)
            ?? throw new InvalidDataException("Empty collaboration message.");
        if (message is OpsMsg edits && byteLength > 0)
            return (edits with { Ops = Decompress(bytes) }, []);
        return (message, bytes);
    }

    private static async Task<bool> ReadExactAsync(Stream stream, byte[] buffer, CancellationToken token, Action? progress)
    {
        int read = 0;
        while (read < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(read), token);
            if (n == 0)
                return false;
            progress?.Invoke();
            read += n;
        }
        return true;
    }
}
