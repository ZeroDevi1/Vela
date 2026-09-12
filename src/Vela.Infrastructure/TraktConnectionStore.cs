using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Vela.Infrastructure;

/// <summary>单文件 DPAPI 保存应用与用户凭据。每次替换有新修订号；退出写空状态，拒绝迟到授权或续期覆盖。</summary>
public sealed class TraktConnectionStore
{
    private static readonly SemaphoreSlim Gate = new(1);
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Vela.Trakt.v1");
    internal string PathKey { get; }
    public TraktConnectionStore(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("Trakt 配置路径必须为绝对路径。");
        PathKey = Path.GetFullPath(path);
    }
    public async Task<TraktConnectionState> LoadAsync(CancellationToken token)
    { await Gate.WaitAsync(token); try { return await ReadAsync(token); } finally { Gate.Release(); } }
    public async Task<TraktConnectionState> CompareExchangeAsync(Guid expectedRevision, TraktConnectionState next, CancellationToken token)
    {
        await Gate.WaitAsync(token);
        try
        {
            using var fileLock = await LockAsync(token);
            if ((await ReadAsync(token)).Revision != expectedRevision) throw new OperationCanceledException("Trakt 会话已变化。");
            return await WriteAsync(next with { Revision = Guid.NewGuid() }, token);
        }
        finally { Gate.Release(); }
    }
    /// <summary>清空全部本机 Trakt 凭据，保留无敏感信息的修订号以阻止旧请求重新登录；不撤销网站授权。</summary>
    public async Task ClearAsync(CancellationToken token)
    { await Gate.WaitAsync(token); try { using var fileLock = await LockAsync(token); await WriteAsync(new(Guid.NewGuid(), null, null, null), token); } finally { Gate.Release(); } }
    private async Task<FileStream> LockAsync(CancellationToken token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PathKey)!);
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try { return new FileStream(PathKey + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException error) when ((error.HResult & 0xffff) is 32 or 33)
            {
                if (waited.Elapsed >= TimeSpan.FromSeconds(5)) throw new IOException("Trakt 配置正被其他进程占用，请稍后重试。");
                await Task.Delay(50, token);
            }
        }
    }
    private async Task<TraktConnectionState> ReadAsync(CancellationToken token)
    {
        byte[] encrypted;
        try { if (new FileInfo(PathKey).Length > 65536) throw new InvalidDataException("Trakt 配置过大。"); encrypted = await File.ReadAllBytesAsync(PathKey, token); }
        catch (FileNotFoundException) { return new(Guid.Empty, null, null, null); }
        catch (DirectoryNotFoundException) { return new(Guid.Empty, null, null, null); }
        var clear = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);
        try
        {
            using var json = JsonDocument.Parse(clear); var root = json.RootElement;
            if (root.GetProperty("schema").GetInt32() != 1) throw new InvalidDataException("Trakt 配置版本无效。");
            var revision = root.GetProperty("revision").GetGuid(); if (revision == Guid.Empty) throw new InvalidDataException("Trakt 配置修订号无效。");
            TraktAppCredentials? credentials = null; TraktTokens? tokens = null; TraktUser? user = null;
            if (root.GetProperty("credentials") is { ValueKind: JsonValueKind.Object } app)
                credentials = new(app.GetProperty("id").GetString()!, app.GetProperty("secret").GetString()!, app.GetProperty("redirectUri").GetString()!);
            if (root.GetProperty("tokens") is { ValueKind: JsonValueKind.Object } session)
                tokens = new(session.GetProperty("access").GetString()!, session.GetProperty("refresh").GetString()!, session.GetProperty("expiresAt").GetDateTimeOffset());
            if (root.GetProperty("user") is { ValueKind: JsonValueKind.Object } profile)
                user = new(profile.GetProperty("name").GetString()!, profile.GetProperty("subject").GetString()!);
            var pending = root.GetProperty("refreshPending").GetBoolean();
            var retryAt = root.GetProperty("retryAt").ValueKind == JsonValueKind.Null ? null : (DateTimeOffset?)root.GetProperty("retryAt").GetDateTimeOffset();
            if (tokens is not null && (credentials is null || user is null || string.IsNullOrWhiteSpace(user.Subject) || string.IsNullOrWhiteSpace(user.UserName))
                || pending && tokens is null) throw new InvalidDataException("Trakt 会话状态不完整。");
            var grant = root.TryGetProperty("scrobbleGrant", out var savedGrant) && savedGrant.ValueKind != JsonValueKind.Null ? savedGrant.GetGuid() : (Guid?)null;
            if (grant == Guid.Empty) throw new InvalidDataException("Trakt 上报授权无效。");
            return new(revision, credentials, tokens, user, pending, retryAt, grant);
        }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }
    private async Task<TraktConnectionState> WriteAsync(TraktConnectionState state, CancellationToken token)
    {
        if (state.Revision == Guid.Empty || state.ScrobbleGrant == Guid.Empty || state.Tokens is not null && (state.Credentials is null || state.User is null || string.IsNullOrWhiteSpace(state.User.UserName) || string.IsNullOrWhiteSpace(state.User.Subject))
            || state.RefreshPending && state.Tokens is null) throw new InvalidDataException("Trakt 状态不完整。");
        var clear = JsonSerializer.SerializeToUtf8Bytes(new { schema = 1, revision = state.Revision,
            credentials = state.Credentials is { } app ? new { id = app.ClientId, secret = app.ClientSecret, redirectUri = app.RedirectUri } : null,
            tokens = state.Tokens is { } session ? new { access = session.AccessToken, refresh = session.RefreshToken, expiresAt = session.ExpiresAt } : null,
            user = state.User is { } user ? new { name = user.UserName, subject = user.Subject } : null, refreshPending = state.RefreshPending, retryAt = state.RetryAt, scrobbleGrant = state.ScrobbleGrant });
        byte[] encrypted;
        try { encrypted = ProtectedData.Protect(clear, Entropy, DataProtectionScope.CurrentUser); }
        finally { CryptographicOperations.ZeroMemory(clear); }
        if (encrypted.Length > 65536) throw new InvalidDataException("Trakt 配置过大。");
        Directory.CreateDirectory(Path.GetDirectoryName(PathKey)!); var temporary = PathKey + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { await File.WriteAllBytesAsync(temporary, encrypted, token); token.ThrowIfCancellationRequested(); File.Move(temporary, PathKey, true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        return state;
    }
}
