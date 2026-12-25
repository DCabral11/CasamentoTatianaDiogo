using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using CasamentoTatianaDiogo.Data;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Auth.OAuth2.Flows;
using Google.Apis.Auth.OAuth2.Responses;
using Google.Apis.Drive.v3;
using Google.Apis.Http;
using Google.Apis.Util.Store;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace CasamentoTatianaDiogo.Services;

public sealed record GoogleDriveConnectionStatus(bool Configured, bool Connected, Guid? ConnectionId = null);

// Identity already provides durable authentication-token storage. Only protected
// server-side tokens are stored there; no tokens belong in SiteContents or views.
public sealed class GoogleDriveOAuthService(IConfiguration configuration, IServiceScopeFactory scopes,
    IDataProtectionProvider protection, IMemoryCache memory, Google.Apis.Http.IHttpClientFactory http)
{
    private const string Provider = "GoogleDrive.OAuth";
    private const string TokenName = "Grant";
    public bool IsSelected => !string.IsNullOrWhiteSpace(configuration["GoogleDrive:OAuth:ClientId"]) ||
        !string.IsNullOrWhiteSpace(configuration["GoogleDrive:OAuth:ClientSecret"]);
    public string? RedirectUri => configuration["GoogleDrive:OAuth:RedirectUri"];
    public bool IsConfigured => !string.IsNullOrWhiteSpace(configuration["GoogleDrive:OAuth:ClientId"]) &&
        !string.IsNullOrWhiteSpace(configuration["GoogleDrive:OAuth:ClientSecret"]) &&
        Uri.TryCreate(RedirectUri, UriKind.Absolute, out var uri) &&
        (uri.Scheme == "https" || uri.Scheme == "http" && uri.IsLoopback) &&
        uri.AbsolutePath == "/Admin/GoogleDrive/Callback" && uri.Query.Length == 0 && uri.Fragment.Length == 0 && uri.UserInfo.Length == 0;

    public PkceGoogleAuthorizationCodeFlow CreateFlow(IDataStore? store = null) => new(new GoogleAuthorizationCodeFlow.Initializer
    {
        ClientSecrets = new ClientSecrets
        {
            ClientId = configuration["GoogleDrive:OAuth:ClientId"],
            ClientSecret = configuration["GoogleDrive:OAuth:ClientSecret"]
        },
        Scopes = [DriveService.Scope.DriveFile],
        IncludeGrantedScopes = false,
        Prompt = "consent select_account",
        DataStore = store,
        HttpClientFactory = http
    });

    public async Task<GoogleDriveConnectionStatus> StatusAsync(CancellationToken ct = default)
    {
        var stored = IsConfigured ? await ReadAsync(ct) : null;
        return new(IsConfigured, stored != null, stored?.Grant.ConnectionId);
    }

    public async Task SaveAsync(string ownerId, TokenResponse token, CancellationToken ct)
    {
        if (!IsConfigured || string.IsNullOrWhiteSpace(token.RefreshToken) || string.IsNullOrWhiteSpace(token.AccessToken))
            throw new InvalidOperationException("Google did not grant offline access.");
        if (!string.IsNullOrWhiteSpace(token.Scope) && !token.Scope.Split(' ').Contains(DriveService.Scope.DriveFile))
            throw new InvalidOperationException("Google Drive permission was not granted.");
        var grant = new Grant(configuration["GoogleDrive:OAuth:ClientId"]!, Guid.NewGuid(), token);
        var protectedValue = Protector(ownerId).Protect(JsonSerializer.Serialize(grant));
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var old = await db.Set<IdentityUserToken<string>>().Where(x => x.LoginProvider == Provider && x.Name == TokenName).ToListAsync(ct);
            var row = old.SingleOrDefault(x => x.UserId == ownerId);
            db.RemoveRange(old.Where(x => x != row));
            if (row != null) row.Value = protectedValue;
            else db.Add(new IdentityUserToken<string> { UserId = ownerId, LoginProvider = Provider, Name = TokenName, Value = protectedValue });
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        });
    }

    public async Task<IConfigurableHttpClientInitializer> CredentialAsync(CancellationToken ct)
    {
        var stored = await ReadAsync(ct) ?? throw new InvalidOperationException("Connect Google Drive in the gallery settings.");
        // The SDK handles expiry and synchronized refreshes. Each new server can
        // reload the durable grant; renewed refresh tokens are persisted below.
        return memory.GetOrCreate((typeof(GoogleDriveOAuthService), stored.Grant.ConnectionId), entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(2);
            var flow = CreateFlow(new RefreshStore(this, stored.OwnerId, stored.Grant.ConnectionId));
            return new UserCredential(flow, stored.OwnerId, stored.Grant.Token);
        })!;
    }

    public async Task<bool> DisconnectAsync(Guid expectedConnection, CancellationToken ct)
    {
        var stored = await ReadAsync(ct);
        if (stored == null || stored.Grant.ConnectionId != expectedConnection) return false;
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var count = await db.Set<IdentityUserToken<string>>().Where(x => x.UserId == stored.OwnerId &&
            x.LoginProvider == Provider && x.Name == TokenName && x.Value == stored.ProtectedValue).ExecuteDeleteAsync(ct);
        memory.Remove((typeof(GoogleDriveOAuthService), expectedConnection));
        return count == 1;
    }

    private IDataProtector Protector(string ownerId) => protection.CreateProtector("Casamento.GoogleDrive.OAuth.Grant.v1", ownerId);
    private sealed record Grant(string ClientId, Guid ConnectionId, TokenResponse Token);
    private sealed record Stored(string OwnerId, Grant Grant, string ProtectedValue);

    private async Task<Stored?> ReadAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var rows = await db.Set<IdentityUserToken<string>>().AsNoTracking()
            .Where(x => x.LoginProvider == Provider && x.Name == TokenName).ToListAsync(ct);
        if (rows.Count != 1 || string.IsNullOrEmpty(rows[0].Value)) return null;
        var row = rows[0];
        try
        {
            var grant = JsonSerializer.Deserialize<Grant>(Protector(row.UserId).Unprotect(row.Value!));
            return grant != null && grant.ClientId == configuration["GoogleDrive:OAuth:ClientId"] && !string.IsNullOrWhiteSpace(grant.Token?.RefreshToken)
                ? new(row.UserId, grant, row.Value!) : null;
        }
        catch (Exception exception) when (exception is CryptographicException or JsonException) { return null; }
    }

    private async Task RefreshAsync(string ownerId, Guid connectionId, TokenResponse token)
    {
        var stored = await ReadAsync(default);
        if (stored == null || stored.OwnerId != ownerId || stored.Grant.ConnectionId != connectionId) return;
        if (string.IsNullOrEmpty(token.RefreshToken)) token.RefreshToken = stored.Grant.Token.RefreshToken;
        var updated = Protector(ownerId).Protect(JsonSerializer.Serialize(stored.Grant with { Token = token }));
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        // A refresh that completes after a disconnect/reconnect cannot restore
        // an old grant or replace the newly authorized account.
        await db.Set<IdentityUserToken<string>>().Where(x => x.UserId == ownerId && x.LoginProvider == Provider &&
            x.Name == TokenName && x.Value == stored.ProtectedValue).ExecuteUpdateAsync(setters => setters.SetProperty(x => x.Value, updated));
    }

    private sealed class RefreshStore(GoogleDriveOAuthService service, string ownerId, Guid connectionId) : IDataStore
    {
        public Task StoreAsync<T>(string key, T value) => value is TokenResponse token && key == ownerId
            ? service.RefreshAsync(ownerId, connectionId, token) : Task.CompletedTask;
        public async Task<T> GetAsync<T>(string key)
        {
            var stored = await service.ReadAsync(default);
            return stored?.OwnerId == ownerId && stored.Grant.ConnectionId == connectionId && stored.Grant.Token is T value ? value : default!;
        }
        public Task DeleteAsync<T>(string key) => Task.CompletedTask;
        public Task ClearAsync() => Task.CompletedTask;
    }
}
