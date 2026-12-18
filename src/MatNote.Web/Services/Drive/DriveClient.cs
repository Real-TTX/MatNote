using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using MatNote.Data;

namespace MatNote.Services.Drive;

/// <summary>An item of a Drive, as the sync needs it.</summary>
public sealed record DriveEntry(long Id, long? ParentId, bool IsFolder, string Name, string? ETag, string? Sha256, bool IsTrashed = false);

/// <summary>Why a Drive did not do what was asked.</summary>
public enum DriveFailure
{
    /// <summary>No answer, too many requests or an error of the server: later again.</summary>
    Unreachable,

    /// <summary>The sign-in is not valid any more.</summary>
    SignedOut,

    /// <summary>The Drive does not let MatNote in (switched off there), or a name or request it does not take.</summary>
    Refused,

    NotFound,

    /// <summary>The name is taken in the folder (<see cref="DriveException.Current"/>: the item that has it, when the Drive says so).</summary>
    NameTaken,

    /// <summary>The file has another version by now (<see cref="DriveException.Current"/>).</summary>
    Changed,

    /// <summary>No room left.</summary>
    Full,
}

/// <summary>A refusal of a Drive, or no answer. The message is for the log and holds no name, address or text.</summary>
public sealed class DriveException(DriveFailure failure, string message, DriveEntry? current = null, Exception? inner = null) : Exception(message, inner)
{
    public DriveFailure Failure { get; } = failure;

    public DriveEntry? Current { get; } = current;
}

/// <summary>The operations on the files of a person's Drive the sync needs (docs/DRIVE.md section 5). Every failure is a <see cref="DriveException"/>.</summary>
public interface IDriveClient
{
    /// <summary>The item, also one in the trash; null when there is none.</summary>
    Task<DriveEntry?> GetAsync(long id, CancellationToken ct);

    /// <summary>What is in a folder (null: the top of the Drive); null when the folder is not there.</summary>
    Task<IReadOnlyList<DriveEntry>?> ListAsync(long? folderId, CancellationToken ct);

    Task<DriveEntry> CreateFolderAsync(long? parentId, string name, CancellationToken ct);

    Task<DriveEntry> CreateFileAsync(long parentId, string name, byte[] content, CancellationToken ct);

    /// <summary>A new version, only when the file still has the version <paramref name="etag"/>.</summary>
    Task<DriveEntry> WriteAsync(long id, string etag, byte[] content, CancellationToken ct);

    Task<DriveEntry> RenameAsync(long id, string name, CancellationToken ct);

    Task<DriveEntry> MoveAsync(long id, long parentId, CancellationToken ct);

    Task TrashAsync(long id, CancellationToken ct);

    /// <summary>For good, with every version; only an item in the trash.</summary>
    Task DeleteAsync(long id, CancellationToken ct);
}

/// <summary>
/// The API for apps of a Drive (<c>/api/v1/drive</c>), the same in MatCloud (a device token) and in a standalone MatDrive (an app password of the account). Nothing of an
/// answer that is not expected is ever shown or logged: the address is the person's, and it may be anything.
/// </summary>
public sealed class HttpDriveClient(HttpClient http, DriveKind kind, string server, string account, string secret, string deviceName) : IDriveClient
{
    /// <summary>The app MatNote is for a Drive (MatCloud's <c>CloudApps.MatNoteServer</c>).</summary>
    public const string App = "matnote";

    public const string HttpClientName = "MatNote.Drive";

    private const int PageSize = 500;

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed record Item(long Id, long? ParentId, string? Kind, string? Name, string? ETag, string? Sha256, bool IsTrashed);

    private sealed record Listing(List<Item>? Items, int Total);

    private sealed record Conflict(Item? Current);

    public async Task<DriveEntry?> GetAsync(long id, CancellationToken ct)
    {
        try
        {
            return Entry(await SendAsync<Item>(HttpMethod.Get, $"items/{id}", null, ct));
        }
        catch (DriveException ex) when (ex.Failure == DriveFailure.NotFound)
        {
            return null;
        }
    }

    public async Task<IReadOnlyList<DriveEntry>?> ListAsync(long? folderId, CancellationToken ct)
    {
        var entries = new List<DriveEntry>();
        try
        {
            while (true)
            {
                var page = await SendAsync<Listing>(HttpMethod.Get, $"items?limit={PageSize}&offset={entries.Count}{(folderId is { } id ? $"&parentId={id}" : string.Empty)}", null, ct);
                entries.AddRange((page.Items ?? []).Select(Entry));
                if (page.Items is not { Count: > 0 } || entries.Count >= page.Total)
                {
                    return entries;
                }
            }
        }
        catch (DriveException ex) when (ex.Failure == DriveFailure.NotFound)
        {
            return null;
        }
    }

    public async Task<DriveEntry> CreateFolderAsync(long? parentId, string name, CancellationToken ct)
        => Entry(await SendAsync<Item>(HttpMethod.Post, "folders", () => JsonContent.Create(new { parentId, name }, options: Json), ct));

    public async Task<DriveEntry> CreateFileAsync(long parentId, string name, byte[] content, CancellationToken ct)
        => Entry(await SendAsync<Item>(HttpMethod.Post, $"files?parentId={parentId}&onConflict=Fail&name={Uri.EscapeDataString(name)}", () => Bytes(content), ct));

    public async Task<DriveEntry> WriteAsync(long id, string etag, byte[] content, CancellationToken ct)
        => Entry(await SendAsync<Item>(HttpMethod.Put, $"items/{id}/content", () => Bytes(content), ct, etag));

    public async Task<DriveEntry> RenameAsync(long id, string name, CancellationToken ct)
        => Entry(await SendAsync<Item>(HttpMethod.Post, $"items/{id}/rename", () => JsonContent.Create(new { name }, options: Json), ct));

    public async Task<DriveEntry> MoveAsync(long id, long parentId, CancellationToken ct)
        => Entry(await SendAsync<Item>(HttpMethod.Post, $"items/{id}/move", () => JsonContent.Create(new { parentId }, options: Json), ct));

    public Task TrashAsync(long id, CancellationToken ct) => SendAsync<Item>(HttpMethod.Post, $"items/{id}/trash", null, ct);

    public async Task DeleteAsync(long id, CancellationToken ct)
    {
        using var response = await AnswerAsync(HttpMethod.Delete, $"items/{id}", null, ct);
    }

    private static ByteArrayContent Bytes(byte[] content)
    {
        var body = new ByteArrayContent(content);
        body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return body;
    }

    private static DriveEntry Entry(Item i)
        => i.Id > 0 && !string.IsNullOrEmpty(i.Name) && i.Kind is "Folder" or "File"
            ? new DriveEntry(i.Id, i.ParentId, i.Kind == "Folder", i.Name!, i.ETag, i.Sha256?.ToLowerInvariant(), i.IsTrashed)
            : throw new DriveException(DriveFailure.Unreachable, "The answer is no item of a Drive.");

    private async Task<T> SendAsync<T>(HttpMethod method, string path, Func<HttpContent>? body, CancellationToken ct, string? ifMatch = null)
    {
        using var response = await AnswerAsync(method, path, body, ct, ifMatch);
        return await ReadAsync<T>(response, ct) ?? throw new DriveException(DriveFailure.Unreachable, "The answer is not the one of a Drive.");
    }

    private async Task<HttpResponseMessage> AnswerAsync(HttpMethod method, string path, Func<HttpContent>? body, CancellationToken ct, string? ifMatch = null)
    {
        using var request = new HttpRequestMessage(method, $"{server}/api/v1/drive/{path}") { Content = body?.Invoke() };
        Sign(request);
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new DriveException(DriveFailure.Unreachable, "The Drive cannot be reached.", inner: ex);
        }

        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        using (response)
        {
            var failure = response.StatusCode switch
            {
                HttpStatusCode.Unauthorized => DriveFailure.SignedOut,
                HttpStatusCode.NotFound => DriveFailure.NotFound,
                HttpStatusCode.Conflict => DriveFailure.NameTaken,
                HttpStatusCode.PreconditionFailed => DriveFailure.Changed,
                HttpStatusCode.InsufficientStorage => DriveFailure.Full,
                HttpStatusCode.BadRequest or HttpStatusCode.Forbidden or HttpStatusCode.RequestEntityTooLarge or HttpStatusCode.PreconditionRequired => DriveFailure.Refused,
                _ => DriveFailure.Unreachable,
            };
            var current = failure is DriveFailure.NameTaken or DriveFailure.Changed && (await ReadAsync<Conflict>(response, ct))?.Current is { Id: > 0 } item ? Entry(item) : null;
            throw new DriveException(failure, $"The Drive answered {(int)response.StatusCode} to {method} {path.Split('?')[0]}.", current);
        }
    }

    private static async Task<T?> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(Json, ct);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or HttpRequestException)
        {
            return default;
        }
    }

    private void Sign(HttpRequestMessage request)
    {
        if (kind == DriveKind.MatCloud)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
            request.Headers.Add("X-MatCloud-Protocol", "1");
            return;
        }

        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(account + ":" + secret)));
        request.Headers.Add("X-App", App);
        request.Headers.Add("X-Device-Name", new string([.. deviceName.Where(c => c is >= ' ' and < (char)127)]));
    }
}
