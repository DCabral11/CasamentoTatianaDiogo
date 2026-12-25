using System.Net;
using System.Net.Http.Json;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CasamentoTatianaDiogo.Data;
using CasamentoTatianaDiogo.Services;
using CasamentoTatianaDiogo.Services.Interfaces;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Auth.OAuth2.Responses;
using Google.Apis.Drive.v3;
using Google.Apis.Http;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace CasamentoTatianaDiogo.Tests;

public class GoogleDriveOAuthTests
{
    [Fact]
    public async Task AdminConnectUsesOfflineAccessPkceAndOneTimeStateWithoutExposingTokens()
    {
        var google = new FakeGoogle();
        using var app = Application(google);
        using var client = app.Client();
        await ExcelImportTests.Login(app, client);
        var start = await Start(client);
        var query = QueryHelpers.ParseQuery(start.Query);
        Assert.Equal(DriveService.Scope.DriveFile, query["scope"]);
        Assert.Equal("offline", query["access_type"]);
        Assert.Contains("consent", query["prompt"].ToString());
        Assert.Equal("S256", query["code_challenge_method"]);
        Assert.Equal("https://localhost/Admin/GoogleDrive/Callback", query["redirect_uri"]);
        Assert.DoesNotContain("oauth-test-secret", start.AbsoluteUri);
        var callback = await client.GetAsync("/Admin/GoogleDrive/Callback?code=approved-code&state=" + query["state"]);
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        Assert.Equal("/Admin/Photos/Settings", callback.Headers.Location!.OriginalString);
        Assert.Contains("no-store", callback.Headers.CacheControl!.ToString());
        Assert.Equal(query["code_challenge"], WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(google.Verifier!))));
        using var scope = app.Services.CreateScope();
        var oauth = scope.ServiceProvider.GetRequiredService<GoogleDriveOAuthService>();
        Assert.True((await oauth.StatusAsync()).Connected);
        var stored = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Set<IdentityUserToken<string>>().SingleAsync();
        Assert.DoesNotContain("private-refresh-token", stored.Value!);
        Assert.DoesNotContain("fresh-access", stored.Value!);
        var page = await client.GetStringAsync("/Admin/Photos/Settings");
        Assert.DoesNotContain("private-refresh-token", page);
        Assert.DoesNotContain("fresh-access", page);
        Assert.Contains("PrepareFolder", page);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/Admin/GoogleDrive/Callback?code=approved-code&state=" + query["state"])).StatusCode);
        Assert.Equal(1, google.CodeExchanges);
    }

    [Theory]
    [InlineData("Connect")]
    [InlineData("PrepareFolder")]
    [InlineData("Disconnect")]
    public async Task ManagementActionsRequireAnAdministratorAndAntiforgery(string action)
    {
        using var app = Application(new FakeGoogle());
        using var client = app.Client();
        var anonymous = await client.PostAsync("/Admin/GoogleDrive/" + action, new FormUrlEncodedContent([]));
        Assert.Equal(HttpStatusCode.Redirect, anonymous.StatusCode);
        Assert.Contains("/Admin/Login", anonymous.Headers.Location!.OriginalString);
        await ExcelImportTests.Login(app, client);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/Admin/GoogleDrive/" + action, new FormUrlEncodedContent([]))).StatusCode);
    }

    [Theory]
    [InlineData("missing-cookie")]
    [InlineData("wrong-state")]
    [InlineData("expired")]
    [InlineData("different-user")]
    public async Task InvalidCallbacksAreRejectedBeforeContactingGoogle(string reason)
    {
        var google = new FakeGoogle();
        var time = new MutableTime();
        using var app = Application(google, time);
        using var client = app.Client();
        await ExcelImportTests.Login(app, client);
        var start = await Start(client);
        var state = QueryHelpers.ParseQuery(start.Query)["state"].ToString();
        if (reason == "wrong-state") state = "wrong";
        if (reason == "expired") time.Advance(TimeSpan.FromMinutes(11));
        if (reason is "different-user" or "missing-cookie")
        {
            using var separate = app.Client();
            await ExcelImportTests.Login(app, separate, "other-admin@example.test");
            if (reason == "different-user")
            {
                // Copy only the original OAuth correlation cookie into a session
                // authenticated as another administrator.
                var response = await Post(client, "Connect");
                var cookie = response.Headers.GetValues("Set-Cookie").Single(x => x.StartsWith("Casamento.GoogleDrive.OAuth="));
                separate.DefaultRequestHeaders.Add("Cookie", cookie.Split(';')[0]);
                state = QueryHelpers.ParseQuery(response.Headers.Location!.Query)["state"].ToString();
            }
            Assert.Equal(HttpStatusCode.BadRequest, (await separate.GetAsync("/Admin/GoogleDrive/Callback?code=code&state=" + state)).StatusCode);
        }
        else Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/Admin/GoogleDrive/Callback?code=code&state=" + state)).StatusCode);
        Assert.Equal(0, google.CodeExchanges);
    }

    [Fact]
    public async Task DeniedConsentDoesNotReplaceAnExistingConnection()
    {
        using var app = Application(new FakeGoogle());
        using var client = app.Client();
        await ExcelImportTests.Login(app, client);
        var before = await Authorize(app);
        var start = await Start(client);
        var state = QueryHelpers.ParseQuery(start.Query)["state"];
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/Admin/GoogleDrive/Callback?error=access_denied&state=" + state)).StatusCode);
        Assert.Equal(before, (await app.Services.GetRequiredService<GoogleDriveOAuthService>().StatusAsync()).ConnectionId);
    }

    [Fact]
    public async Task RefreshTokensSurviveNewInstancesAndRotatedTokensArePersisted()
    {
        var google = new FakeGoogle();
        using var app = Application(google);
        using var client = app.Client();
        await ExcelImportTests.Login(app, client);
        await Authorize(app, expired: true);
        var oauth = app.Services.GetRequiredService<GoogleDriveOAuthService>();
        var credential = Assert.IsType<UserCredential>(await oauth.CredentialAsync(default));
        Assert.Equal("renewed-access", await credential.GetAccessTokenForRequestAsync());
        Assert.Equal(1, google.Refreshes);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var another = new GoogleDriveOAuthService(app.Services.GetRequiredService<IConfiguration>(),
            app.Services.GetRequiredService<IServiceScopeFactory>(), app.Services.GetRequiredService<IDataProtectionProvider>(), cache, google);
        var loaded = Assert.IsType<UserCredential>(await another.CredentialAsync(default));
        Assert.Equal("rotated-refresh", loaded.Token.RefreshToken);
        Assert.Equal("renewed-access", await loaded.GetAccessTokenForRequestAsync());
        Assert.Equal(1, google.Refreshes);
    }

    [Fact]
    public async Task PersonalDriveFolderIsCreatedReusedValidatedAndReceivesResumableUploads()
    {
        var google = new FakeGoogle();
        using var app = Application(google);
        using var client = app.Client();
        await ExcelImportTests.Login(app, client);
        var connection = await Authorize(app);
        var prepared = await Post(client, "PrepareFolder", new() { ["connectionId"] = connection.ToString() });
        Assert.Equal(HttpStatusCode.Redirect, prepared.StatusCode);
        using (var scope = app.Services.CreateScope())
            Assert.Equal("personal-folder", (await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().PhotoUploadSettings.SingleAsync()).GoogleDriveFolderId);
        Assert.Equal(HttpStatusCode.Redirect, (await Post(client, "PrepareFolder", new() { ["connectionId"] = connection.ToString() })).StatusCode);
        Assert.Equal(1, google.FolderCreations);
        var folders = app.Services.GetRequiredService<IGoogleDriveFolders>();
        Assert.Equal("personal-folder", (await folders.GetFolderAsync("personal-folder", default)).Id);
        var drive = app.Services.GetRequiredService<GoogleDriveService>();
        var session = await drive.BeginUploadAsync("photo.jpg", "image/jpeg", 4, "personal-folder", default);
        var complete = await drive.UploadChunkAsync(session.UploadUri, session.FileId, new MemoryStream([1, 2, 3, 4]), 0, 4, 4, default);
        Assert.Equal("photo-1", complete.CompletedFile!.FileId);
        Assert.Equal("personal-folder", google.UploadFolder);
        Assert.True(google.AuthenticatedDriveRequests >= 5);
    }

    [Fact]
    public async Task DisconnectPreventsUploadsAndAnOldRefreshCannotRestoreTheGrant()
    {
        var google = new FakeGoogle();
        using var app = Application(google);
        using var client = app.Client();
        await ExcelImportTests.Login(app, client);
        var connection = await Authorize(app, expired: true);
        var oauth = app.Services.GetRequiredService<GoogleDriveOAuthService>();
        var inFlight = Assert.IsType<UserCredential>(await oauth.CredentialAsync(default));
        Assert.Equal(HttpStatusCode.Conflict, (await Post(client, "Disconnect", new() { ["connectionId"] = Guid.NewGuid().ToString() })).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await Post(client, "Disconnect", new() { ["connectionId"] = connection.ToString() })).StatusCode);
        await inFlight.RefreshTokenAsync(default);
        Assert.False((await oauth.StatusAsync()).Connected);
        await Assert.ThrowsAsync<InvalidOperationException>(() => oauth.CredentialAsync(default));
        using var scope = app.Services.CreateScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Set<IdentityUserToken<string>>().ToListAsync());
        Assert.False((await scope.ServiceProvider.GetRequiredService<IPhotoUploadService>().GetWindowAsync()).open);
        Assert.Equal(0, google.FolderCreations);
    }

    [Fact]
    public async Task ARefreshFromAnOldConnectionCannotOverwriteAReconnectedAccount()
    {
        using var app = Application(new FakeGoogle());
        using var client = app.Client();
        await ExcelImportTests.Login(app, client);
        await Authorize(app, expired: true);
        var oauth = app.Services.GetRequiredService<GoogleDriveOAuthService>();
        var old = Assert.IsType<UserCredential>(await oauth.CredentialAsync(default));
        var newId = await Authorize(app);
        await old.RefreshTokenAsync(default);
        Assert.Equal(newId, (await oauth.StatusAsync()).ConnectionId);
        var current = Assert.IsType<UserCredential>(await oauth.CredentialAsync(default));
        Assert.Equal("private-refresh-token", current.Token.RefreshToken);
    }

    [Fact]
    public async Task InaccessibleFoldersCannotBeEnabledAndProviderErrorsKeepTheConfiguredDestination()
    {
        var google = new FakeGoogle();
        using var app = Application(google);
        using var client = app.Client();
        await ExcelImportTests.Login(app, client);
        var connection = await Authorize(app);
        google.RejectFolder = true;
        var settings = new Dictionary<string, string>
        {
            ["Id"] = "1", ["IsEnabled"] = "true", ["GoogleDriveFolderId"] = "unavailable-folder",
            ["__RequestVerificationToken"] = await HttpTests.AntiforgeryToken(client, "/Admin/Photos/Settings")
        };
        var response = await client.PostAsync("/Admin/Photos/Settings", new FormUrlEncodedContent(settings));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("não tem acesso de escrita", WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()));
        google.RejectAllDrive = true;
        Assert.Equal(HttpStatusCode.Redirect, (await Post(client, "PrepareFolder", new() { ["connectionId"] = connection.ToString() })).StatusCode);
        using var scope = app.Services.CreateScope();
        Assert.Equal("test-folder", (await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().PhotoUploadSettings.SingleAsync()).GoogleDriveFolderId);
    }

    [Fact]
    public async Task MissingOfflineConsentDoesNotPersistAConnection()
    {
        var google = new FakeGoogle { NoRefreshToken = true };
        using var app = Application(google);
        using var client = app.Client();
        await ExcelImportTests.Login(app, client);
        var start = await Start(client);
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/Admin/GoogleDrive/Callback?code=code&state=" + QueryHelpers.ParseQuery(start.Query)["state"])).StatusCode);
        Assert.False((await app.Services.GetRequiredService<GoogleDriveOAuthService>().StatusAsync()).Connected);
    }

    private static HttpTests.TestApplication Application(FakeGoogle google, TimeProvider? time = null) => new(time: time)
    {
        ConfigurationOverrides = new Dictionary<string, string?>
        {
            ["GoogleDrive:OAuth:ClientId"] = "oauth-test-client.apps.googleusercontent.com",
            ["GoogleDrive:OAuth:ClientSecret"] = "oauth-test-secret",
            ["GoogleDrive:OAuth:RedirectUri"] = "https://localhost/Admin/GoogleDrive/Callback"
        },
        ServicesOverride = services =>
        {
            services.RemoveAll<Google.Apis.Http.IHttpClientFactory>();
            services.AddSingleton<Google.Apis.Http.IHttpClientFactory>(google);
        }
    };

    private static async Task<Guid> Authorize(HttpTests.TestApplication app, bool expired = false)
    {
        using var scope = app.Services.CreateScope();
        var owner = (await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Users.SingleAsync()).Id;
        var oauth = app.Services.GetRequiredService<GoogleDriveOAuthService>();
        await oauth.SaveAsync(owner, new TokenResponse
        {
            AccessToken = "fresh-access", RefreshToken = "private-refresh-token", ExpiresInSeconds = 3600,
            IssuedUtc = DateTime.UtcNow.AddHours(expired ? -2 : 0), Scope = DriveService.Scope.DriveFile
        }, default);
        return (await oauth.StatusAsync()).ConnectionId!.Value;
    }

    private static async Task<Uri> Start(HttpClient client)
    {
        var response = await Post(client, "Connect");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("accounts.google.com", response.Headers.Location!.Host);
        Assert.Contains(response.Headers.GetValues("Set-Cookie"), x => x.StartsWith("Casamento.GoogleDrive.OAuth=") && x.Contains("httponly", StringComparison.OrdinalIgnoreCase) && x.Contains("secure", StringComparison.OrdinalIgnoreCase));
        return response.Headers.Location;
    }
    private static async Task<HttpResponseMessage> Post(HttpClient client, string action, Dictionary<string, string>? fields = null)
    {
        fields ??= [];
        fields["__RequestVerificationToken"] = await HttpTests.AntiforgeryToken(client, "/Admin/Photos/Settings");
        return await client.PostAsync("/Admin/GoogleDrive/" + action, new FormUrlEncodedContent(fields));
    }

    private sealed class FakeGoogle : Google.Apis.Http.HttpClientFactory
    {
        public int CodeExchanges, Refreshes, FolderCreations, AuthenticatedDriveRequests;
        public string? Verifier, UploadFolder;
        public bool FolderExists, RejectFolder, RejectAllDrive, NoRefreshToken;
        protected override HttpMessageHandler CreateHandler(CreateHttpClientArgs args) => new Handler(this);
        private sealed class Handler(FakeGoogle google) : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                var uri = request.RequestUri!;
                if (uri.Host == "oauth2.googleapis.com")
                {
                    var fields = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(ct));
                    Assert.Equal("oauth-test-secret", fields["client_secret"]);
                    if (fields["grant_type"] == "refresh_token")
                    {
                        google.Refreshes++;
                        return Json(new { access_token = "renewed-access", refresh_token = "rotated-refresh", expires_in = 3600, token_type = "Bearer", scope = DriveService.Scope.DriveFile });
                    }
                    google.CodeExchanges++;
                    google.Verifier = fields["code_verifier"];
                    Assert.False(string.IsNullOrEmpty(google.Verifier));
                    return Json(new { access_token = "fresh-access", refresh_token = google.NoRefreshToken ? null : "private-refresh-token", expires_in = 3600, token_type = "Bearer", scope = DriveService.Scope.DriveFile });
                }
                Assert.Equal("www.googleapis.com", uri.Host);
                Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
                Assert.Contains(request.Headers.Authorization!.Parameter, new[] { "fresh-access", "renewed-access" });
                google.AuthenticatedDriveRequests++;
                if (google.RejectAllDrive) return new(HttpStatusCode.Forbidden) { Content = JsonContent.Create(new { error = new { code = 403, message = "private-provider-error" } }) };
                if (uri.AbsolutePath.Contains("generateIds")) return Json(new { ids = new[] { "photo-1" } });
                if (uri.AbsolutePath == "/upload/drive/v3/files")
                {
                    var metadata = await ReadJson(request.Content!, ct);
                    google.UploadFolder = metadata.GetProperty("parents")[0].GetString();
                    var response = new HttpResponseMessage(HttpStatusCode.OK);
                    response.Headers.Location = new("https://www.googleapis.com/upload/test-session");
                    return response;
                }
                if (uri.AbsolutePath == "/upload/test-session") return Json(new { id = "photo-1", webViewLink = "https://drive.google.com/file/d/photo-1/view" });
                if (request.Method == HttpMethod.Get && uri.AbsolutePath.EndsWith("/personal-folder"))
                {
                    if (google.RejectFolder) return new(HttpStatusCode.NotFound) { Content = JsonContent.Create(new { error = new { code = 404, message = "missing" } }) };
                    return Json(new { id = "personal-folder", name = "Fotografias", mimeType = "application/vnd.google-apps.folder", trashed = false, capabilities = new { canAddChildren = true } });
                }
                if (request.Method == HttpMethod.Get && uri.AbsolutePath.EndsWith("/unavailable-folder"))
                    return new(HttpStatusCode.NotFound) { Content = JsonContent.Create(new { error = new { code = 404, message = "missing" } }) };
                if (request.Method == HttpMethod.Get)
                    return Json(new { files = google.FolderExists ? new[] { new { id = "personal-folder", name = "Fotografias" } } : [] });
                var folder = await ReadJson(request.Content!, ct);
                Assert.Equal("application/vnd.google-apps.folder", folder.GetProperty("mimeType").GetString());
                Assert.False(folder.TryGetProperty("parents", out _));
                google.FolderCreations++;
                google.FolderExists = true;
                return Json(new { id = "personal-folder", name = "Fotografias do casamento" });
            }
            private static HttpResponseMessage Json(object body) => new(HttpStatusCode.OK) { Content = JsonContent.Create(body) };
            private static async Task<JsonElement> ReadJson(HttpContent content, CancellationToken ct)
            {
                var stream = await content.ReadAsStreamAsync(ct);
                if (content.Headers.ContentEncoding.Contains("gzip"))
                {
                    using var decompressed = new GZipStream(stream, CompressionMode.Decompress, leaveOpen: true);
                    return await JsonSerializer.DeserializeAsync<JsonElement>(decompressed, cancellationToken: ct);
                }
                return await JsonSerializer.DeserializeAsync<JsonElement>(stream, cancellationToken: ct);
            }
        }
    }
}
