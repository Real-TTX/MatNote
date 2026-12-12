using System.Security.Cryptography;
using MatNote.Data;
using MatNote.Services.Export;
using Microsoft.EntityFrameworkCore;
using ThixNote.Domain;

namespace MatNote.Services;

/// <summary>
/// Notes protected with a password (<see cref="NoteType.Protected"/>, docs/CLOUD-MODULE.md 1.2): the bytes are a ThixNote <c>.txts</c> file, opened and saved only in the
/// browser (wwwroot/js/note-crypt-core.js, held to ThixNote.Domain by its fixtures). The server never encrypts or decrypts; it refuses bytes that are no protected note,
/// and it keeps nothing readable of the text: protecting a note deletes its history and its links, a protected note has no search text and no attachments, and a plain
/// text replaces it only by a deliberate <see cref="UnprotectAsync"/>.
/// </summary>
public sealed class ProtectedNotes(NoteDb db, NoteService notes)
{
    /// <summary>The extension of a protected note's file (ThixNote's).</summary>
    public const string Extension = ".txts";

    public const string ContentType = "application/octet-stream";

    /// <summary>
    /// Whether the bytes are a protected note of ThixNote's format. The package reads the header (MatNote does not know the layout): an empty key is refused for its
    /// salt only after the header was read, so a well-formed file says "wrong password" and anything else "no such file". Nothing is derived or decrypted.
    /// (ThixNote.Domain 1.1 may offer this as a member of its own.)
    /// </summary>
    public static bool IsWellFormed(byte[]? bytes)
    {
        if (bytes is null || !NoteEncryption.LooksEncrypted(bytes))
        {
            return false;
        }

        try
        {
            NoteEncryption.Decrypt(bytes, new EncryptionKey([], [], 0));
            return false;
        }
        catch (InvalidPasswordException)
        {
            return true;
        }
        catch (InvalidNoteFileException)
        {
            return false;
        }
    }

    /// <summary>A file name is a protected note when it ends with .txts and its bytes are well-formed (an upload, an import, a copy).</summary>
    public static bool IsProtectedFile(string? fileName, byte[]? bytes)
        => fileName?.EndsWith(Extension, StringComparison.OrdinalIgnoreCase) == true && IsWellFormed(bytes);

    /// <summary>The stamp of the last save (microseconds of the update date), as the pages compare it.</summary>
    public static long StampOf(Note note) => note.UpdateDate.Ticks / 10;

    /// <summary>The encrypted bytes of a protected note.</summary>
    public Task<byte[]?> BytesAsync(long noteId) => notes.FileBytesAsync(noteId);

    /// <summary>
    /// Protects a Markdown or plain text note: the browser sent the text encrypted with a new password. Its text, search text, history and links go; the bytes are
    /// kept. Null on success, else the message.
    /// </summary>
    public async Task<string?> ProtectAsync(Note note, byte[] bytes, long maxBytes)
    {
        if (note.Type is not (NoteType.Markdown or NoteType.PlainText))
        {
            return "Only a Markdown or plain text note can be protected with a password.";
        }

        if (await db.NoteAttachments.AnyAsync(a => a.NoteId == note.Id))
        {
            return "Remove the attached files first: attachments are not encrypted.";
        }

        if (Check(bytes, maxBytes) is { } problem)
        {
            return problem;
        }

        await using var transaction = await db.Database.BeginTransactionAsync();
        note.Type = NoteType.Protected;
        note.Content = string.Empty;
        note.SearchText = string.Empty;
        await StoreAsync(note, bytes);

        // nothing readable of the text stays on the server: the old states (plain text) and what the text linked to
        await db.NoteVersions.Where(v => v.NoteId == note.Id).ExecuteDeleteAsync();
        await db.NoteLinks.Where(l => l.SourceNoteId == note.Id).ExecuteDeleteAsync();
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return null;
    }

    /// <summary>The new encrypted bytes of a protected note (a save in the browser, or a new password). Null on success, else the message.</summary>
    public async Task<string?> SaveAsync(Note note, byte[] bytes, long maxBytes)
    {
        if (note.Type != NoteType.Protected)
        {
            return "This note is not protected.";
        }

        if (Check(bytes, maxBytes) is { } problem)
        {
            return problem;
        }

        await StoreAsync(note, bytes);
        await db.SaveChangesAsync();
        return null;
    }

    /// <summary>Removes the protection on purpose: the browser decrypted the note and sends its text. The note becomes Markdown (ThixNote's rule).</summary>
    public async Task<string?> UnprotectAsync(Note note, string text)
    {
        if (note.Type != NoteType.Protected)
        {
            return "This note is not protected.";
        }

        if (text.Length > NoteService.MaxTextLength)
        {
            return "The text is too long.";
        }

        note.Type = NoteType.Markdown;
        note.Content = text;
        note.FileName = null;
        note.ContentType = null;
        note.FileSize = 0;
        await notes.SaveAsync(note, null, null);
        return null;
    }

    private static string? Check(byte[] bytes, long maxBytes)
    {
        if (!IsWellFormed(bytes))
        {
            return "That is no note protected with a password (the file is not encrypted the way MatNote and ThixNote do).";
        }

        return bytes.Length > maxBytes ? "The note is too big for this server." : null;
    }

    private async Task StoreAsync(Note note, byte[] bytes)
    {
        note.FileName = FileNames.Safe(note.Title) + Extension;
        note.ContentType = ContentType;
        note.FileSize = bytes.Length;
        var row = await db.NoteFiles.FirstOrDefaultAsync(f => f.NoteId == note.Id);
        if (row is null)
        {
            row = new NoteFile { NoteId = note.Id };
            db.NoteFiles.Add(row);
        }

        row.Data = bytes;
        row.Sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }
}
