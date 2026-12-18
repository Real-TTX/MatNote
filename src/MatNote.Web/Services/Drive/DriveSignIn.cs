using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using MatNote.Data;
using MatNote.Hosting;

namespace MatNote.Services.Drive;

/// <summary>A sign-in at a Drive that waits for the person in the browser: the code they compare and the page of the Drive that asks them.</summary>
public sealed record DriveSignIn(DriveKind Kind, string Server, string Code, string Url, DateTime ExpiresDate, string DeviceName)
{
    /// <summary>What the Drive wants to hear when it is asked whether the person decided; never shown.</summary>
    internal string PollSecret { get; init; } = string.Empty;
}

/// <summary>How a sign-in stands.</summary>
public enum DriveSignInState
{
    /// <summary>None is running.</summary>
    None,
    Waiting,
    Done,
    Refused,
    Expired,
}

/// <summary>What the person allowed: the account and the token or app password (once).</summary>
public sealed record DriveSignedIn(DriveKind Kind, string Server, string Account, string Secret, string DeviceName);

/// <summary>Why a sign-in could not start.</summary>
public enum DriveSignInProblem
{
    BadAddress,
    Unreachable,

    /// <summary>Something answers there, but it is no MatCloud and no MatDrive, or one that does not know MatNote yet.</summary>
    NotADrive,
}

public sealed class DriveSignInException(DriveSignInProblem problem, Exception? inner = null) : Exception(problem.ToString(), inner)
{
    public DriveSignInProblem Problem { get; } = problem;
}

/// <summary>
/// The sign-in of this MatNote at a Drive for one person, in the browser and with a code (docs/DRIVE.md section 6): a standalone MatDrive
/// (<c>/api/v1/drive/device/start</c> + <c>poll</c>, an app password) or a MatCloud (<c>/api/v1/devices/link</c> + <c>poll</c>, a device token of the app <c>matnote</c>);
/// what answers at the address says which. The running sign-ins are kept in memory (a restart asks once more). What a server answers is never shown: the address is
/// whatever the person typed.
/// </summary>
public sealed class DriveSignIns(IHttpClientFactory http, NoteAddresses addresses)
{
    private readonly ConcurrentDictionary<long, DriveSignIn> _running = new();

    private sealed record Info(string? Product);

    private sealed record DriveStart(string? DeviceCode, string? UserCode, string? VerificationUrl, int ExpiresIn);

    private sealed record DrivePoll(string? Status, string? Email, string? AppPassword);

    private sealed record CloudStart(string? Code, string? VerificationUrl, string? PollToken, int ExpiresInSeconds);

    private sealed record CloudPoll(string? State, CloudLogin? Login);

    private sealed record CloudLogin(string? Token, CloudAccount? Account);

    private sealed record CloudAccount(string? UserName);

    /// <summary>The sign-in of a person that is running, or null.</summary>
    public DriveSignIn? Current(long personId) => _running.TryGetValue(personId, out var running) && running.ExpiresDate > DateTime.UtcNow ? running : null;

    public void Cancel(long personId) => _running.TryRemove(personId, out _);

    /// <summary>Starts the sign-in of a person at <paramref name="address"/>; this MatNote is called <paramref name="deviceName"/> there. A <see cref="DriveSignInException"/> says why not.</summary>
    public async Task<DriveSignIn> StartAsync(long personId, string? address, string deviceName, CancellationToken ct)
    {
        var server = Normalize(address) ?? throw new DriveSignInException(DriveSignInProblem.BadAddress);
        using var client = http.CreateClient(HttpDriveClient.HttpClientName);

        // a standalone MatDrive says so without a sign-in; a MatCloud has no such route, or wants a token for it
        DriveSignIn running;
        if (await CallAsync<Info>(client, HttpMethod.Get, $"{server}/api/v1/drive/info", null, ct) is (_, { Product: "MatDrive" }))
        {
            var (_, start) = await CallAsync<DriveStart>(client, HttpMethod.Post, $"{server}/api/v1/drive/device/start", new { app = HttpDriveClient.App, deviceName }, ct);
            running = start is { DeviceCode.Length: > 0, UserCode.Length: > 0 }
                ? new DriveSignIn(DriveKind.MatDrive, server, start.UserCode, PageOf(server, start.VerificationUrl), Until(start.ExpiresIn), deviceName) { PollSecret = start.DeviceCode }
                : throw new DriveSignInException(DriveSignInProblem.NotADrive);
        }
        else
        {
            var body = new { deviceName, platform = "server", appVersion = addresses.AppVersion, app = HttpDriveClient.App };
            var (_, start) = await CallAsync<CloudStart>(client, HttpMethod.Post, $"{server}/api/v1/devices/link", body, ct);
            running = start is { PollToken.Length: > 0, Code.Length: > 0 }
                ? new DriveSignIn(DriveKind.MatCloud, server, start.Code, PageOf(server, start.VerificationUrl), Until(start.ExpiresInSeconds), deviceName) { PollSecret = start.PollToken }
                : throw new DriveSignInException(DriveSignInProblem.NotADrive);
        }

        _running[personId] = running;
        return running;
    }

    /// <summary>Asks once whether the person decided. <see cref="DriveSignInState.Done"/> comes once, with what they allowed.</summary>
    public async Task<(DriveSignInState State, DriveSignedIn? Result)> PollAsync(long personId, CancellationToken ct)
    {
        if (!_running.TryGetValue(personId, out var running))
        {
            return (DriveSignInState.None, null);
        }

        if (running.ExpiresDate <= DateTime.UtcNow)
        {
            return End(DriveSignInState.Expired);
        }

        using var client = http.CreateClient(HttpDriveClient.HttpClientName);
        try
        {
            if (running.Kind == DriveKind.MatDrive)
            {
                var (status, poll) = await CallAsync<DrivePoll>(client, HttpMethod.Post, $"{running.Server}/api/v1/drive/device/poll", new { deviceCode = running.PollSecret }, ct);
                return status switch
                {
                    HttpStatusCode.OK when poll is { Email.Length: > 0, AppPassword.Length: > 0 } => Finished(poll.Email, poll.AppPassword),
                    HttpStatusCode.Forbidden => End(DriveSignInState.Refused),
                    HttpStatusCode.Gone => End(DriveSignInState.Expired),
                    _ => (DriveSignInState.Waiting, null),
                };
            }

            var (_, answer) = await CallAsync<CloudPoll>(client, HttpMethod.Post, $"{running.Server}/api/v1/devices/link/poll", new { pollToken = running.PollSecret }, ct);
            return answer?.State switch
            {
                "Approved" when answer.Login is { Token.Length: > 0 } login => Finished(login.Account?.UserName ?? string.Empty, login.Token),
                "Denied" => End(DriveSignInState.Refused),
                "Expired" => End(DriveSignInState.Expired),
                _ => (DriveSignInState.Waiting, null),
            };
        }
        catch (DriveSignInException)
        {
            return (DriveSignInState.Waiting, null); // no answer for a moment: the next question comes in a few seconds
        }

        (DriveSignInState, DriveSignedIn?) Finished(string account, string secret)
            => _running.TryRemove(new KeyValuePair<long, DriveSignIn>(personId, running))
                ? (DriveSignInState.Done, new DriveSignedIn(running.Kind, running.Server, account, secret, running.DeviceName))
                : (DriveSignInState.None, null); // another window was faster, or the person cancelled

        (DriveSignInState, DriveSignedIn?) End(DriveSignInState state)
        {
            _running.TryRemove(new KeyValuePair<long, DriveSignIn>(personId, running));
            return (state, null);
        }
    }

    /// <summary>Tells a MatCloud that the device is gone (a MatDrive has no such call: the person removes the app password there).</summary>
    public async Task SignOutAsync(DriveKind kind, string server, string secret, CancellationToken ct)
    {
        if (kind != DriveKind.MatCloud || secret.Length == 0)
        {
            return;
        }

        try
        {
            using var client = http.CreateClient(HttpDriveClient.HttpClientName);
            using var request = new HttpRequestMessage(HttpMethod.Post, server + "/api/v1/devices/logout");
            request.Headers.Authorization = new("Bearer", secret);
            request.Headers.Add("X-MatCloud-Protocol", "1");
            using var response = await client.SendAsync(request, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            // the token is forgotten here anyway
        }
    }

    /// <summary><c>matcloud.info</c> → <c>https://matcloud.info</c>; null for what is no address.</summary>
    public static string? Normalize(string? address)
    {
        var text = address?.Trim() ?? string.Empty;
        if (text.Length is 0 or > 300)
        {
            return null;
        }

        if (!text.Contains("://", StringComparison.Ordinal))
        {
            text = "https://" + text;
        }

        return Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" && uri.Host.Length > 0 && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0
            ? $"{uri.Scheme}://{uri.Authority}{uri.AbsolutePath.TrimEnd('/')}"
            : null;
    }

    /// <summary>
    /// How a Drive is reached. The address is typed by a person and asked by the server: the addresses where a cloud provider hands its machines secrets (link-local) are
    /// never called, whatever a name says in this moment. Others of the own network are allowed on purpose – a MatDrive at home is there. No redirect is followed.
    /// </summary>
    internal static SocketsHttpHandler Handler() => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        ConnectTimeout = TimeSpan.FromSeconds(10),
        ConnectCallback = async (context, ct) =>
        {
            var allowed = (await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct)).Where(a => !IsLinkLocal(a)).ToArray();
            if (allowed.Length == 0)
            {
                throw new HttpRequestException("The address is not allowed.");
            }

            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(allowed, context.DnsEndPoint.Port, ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        },
    };

    /// <summary>169.254.0.0/16 and fe80::/10.</summary>
    public static bool IsLinkLocal(IPAddress address)
    {
        var ip = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        return ip.IsIPv6LinkLocal || (ip.AddressFamily == AddressFamily.InterNetwork && ip.GetAddressBytes() is [169, 254, ..]);
    }

    /// <summary>The page of the sign-in. It may have another host than the server (its public address); it is always a web page.</summary>
    private static string PageOf(string server, string? url)
        => Uri.TryCreate(url, UriKind.Absolute, out var page) && page.Scheme is "https" or "http" ? page!.AbsoluteUri : server;

    private static DateTime Until(int seconds) => DateTime.UtcNow.AddSeconds(Math.Clamp(seconds, 60, 1800));

    private static async Task<(HttpStatusCode Status, T? Body)> CallAsync<T>(HttpClient client, HttpMethod method, string url, object? body, CancellationToken ct)
        where T : class
    {
        try
        {
            using var request = new HttpRequestMessage(method, url) { Content = body is null ? null : JsonContent.Create(body, options: HttpDriveClient.Json) };
            request.Headers.Add("X-MatCloud-Protocol", "1");
            using var response = await client.SendAsync(request, ct);
            try
            {
                return (response.StatusCode, await response.Content.ReadFromJsonAsync<T>(HttpDriveClient.Json, ct));
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException)
            {
                return (response.StatusCode, null);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new DriveSignInException(DriveSignInProblem.Unreachable, ex);
        }
    }
}
