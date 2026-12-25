using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using CasamentoTatianaDiogo.Data;
using CasamentoTatianaDiogo.Models;
using CasamentoTatianaDiogo.Services.Interfaces;
using CasamentoTatianaDiogo.ViewModels;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace CasamentoTatianaDiogo.Tests;

public class HttpTests
{
    [Fact]
    public async Task AdminReturnLinkIsAvailableWithTheMobileMenuClosed()
    {
        using var app = new TestApplication();
        using var client = app.Client();
        Assert.DoesNotContain("admin-return", await client.GetStringAsync("/Admin/Login"));
        await ExcelImportTests.Login(app, client);

        foreach (var path in new[] { "/Admin/Settings/Index", "/Admin/Photos/Settings", "/Admin/Musicas", "/Admin/Guests/Create" })
        {
            var html = await client.GetStringAsync(path);
            var link = Assert.Single(Regex.Matches(html, @"<a\b[^>]*\badmin-return\b[^>]*>[\s\S]*?</a>").Cast<Match>());
            Assert.Contains("href=\"/Admin/Dashboard/Index\"", link.Value);
            Assert.Contains("Voltar ao painel", link.Value);
            Assert.Single(Regex.Matches(html, "Voltar ao painel").Cast<Match>());
            Assert.InRange(link.Index, 0, html.IndexOf("id=\"nav\"", StringComparison.Ordinal));
        }

        Assert.Contains("Voltar ao site", await client.GetStringAsync("/Admin/Dashboard/Index"));
        Assert.DoesNotContain("admin-return", await client.GetStringAsync("/Information"));
    }

    [Fact]
    public async Task SpotifySettingAcceptsOneTrackAndOnlyWrapsPublicNavigations()
    {
        using var app = new TestApplication();
        using var client = app.Client();
        client.DefaultRequestHeaders.Add("Sec-Fetch-Dest", "document");
        Assert.DoesNotContain("id=\"guest-page\"", await client.GetStringAsync("/"));
        const string track = "https://open.spotify.com/track/4cOdK2wGLETKBW3PvgPWqT";
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var settings = await db.WeddingSettings.SingleAsync();
            settings.SpotifyTrackUrl = track;
            await db.SaveChangesAsync();
        }
        var shell = await client.GetStringAsync("/Rsvp?submitted=True");
        Assert.Contains("data-track=\"" + track + "\"", shell);
        Assert.Contains("?submitted=True&amp;sitePage=1", shell);
        Assert.DoesNotContain("id=\"guest-page\"", await client.GetStringAsync("/Admin/Login"));
        Assert.DoesNotContain("id=\"guest-page\"", await client.GetStringAsync("/Rsvp?sitePage=1"));
        client.DefaultRequestHeaders.Remove("Sec-Fetch-Dest");
        client.DefaultRequestHeaders.Add("Sec-Fetch-Dest", "iframe");
        Assert.Contains("guest-search", await client.GetStringAsync("/Rsvp"));
        Assert.Equal(track, Services.SpotifyTrack.Normalize(track.Replace("/track/", "/intl-pt/track/") + "?si=123"));
        Assert.Null(Services.SpotifyTrack.Normalize(track.Replace("/track/", "/playlist/")));
        Assert.Null(Services.SpotifyTrack.Normalize(track.Replace("open.spotify.com", "open.spotify.com.example.org")));
    }

    [Fact]
    public async Task SavedThemeReachesGuestAdminAndRecoveryPages()
    {
        using var app = new TestApplication();
        using var client = app.Client();
        await client.GetStringAsync("/"); // Warm the layout with the original settings.
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var settings = await db.WeddingSettings.SingleAsync();
            settings.LogoPath = "/images/custom-logo.svg";
            settings.PrimaryColor = "#fcf7e8";
            settings.SecondaryColor = "#183929";
            await db.SaveChangesAsync();
        }

        foreach (var path in new[] { "/", "/Information", "/Rsvp", "/Photos", "/Admin/Login", "/pagina-inexistente" })
        {
            var response = await client.GetAsync(path);
            var html = await response.Content.ReadAsStringAsync();
            Assert.Contains("src=\"/images/custom-logo.svg\"", html);
            Assert.Contains("--primary:#FCF7E8;", html);
            Assert.Contains("--secondary:#183929;", html);
            Assert.Contains("--on-primary:#000000;", html);
            Assert.Contains("data-bs-theme=\"dark\"", html);
        }
    }

    [Fact]
    public async Task InformationOffersTravelGuidanceAndADatedCalendarDownload()
    {
        using var app = new TestApplication();
        using var client = app.Client();
        var page = await client.GetStringAsync("/Information");
        Assert.DoesNotContain("download=\"casamento.ics\"", page);
        Assert.Contains("Estacionamento", page);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/Information/Calendar")).StatusCode);

        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var wedding = await db.WeddingSettings.SingleAsync();
        wedding.WeddingDateTime = new DateTime(2027, 6, 5, 11, 0, 0);
        wedding.CeremonyLocationName = "Igreja de São Pedro";
        wedding.CeremonyAddress = "Praça, 2";
        wedding.ReceptionLocationName = "Quinta";
        wedding.ReceptionAddress = new string('á', 70);
        await db.SaveChangesAsync();

        const string adminUrl = "/Admin/Content/Travel";
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync(adminUrl)).StatusCode);
        await ExcelImportTests.Login(app, client);
        var fields = new Dictionary<string, string>
        {
            ["guidance[InformationParking]"] = "Entrada pela rua lateral.",
            ["guidance[InformationTransport]"] = "Autocarro junto à estação.",
            ["guidance[InformationLodging]"] = "Pedir a tarifa de grupo.",
            ["__RequestVerificationToken"] = await AntiforgeryToken(client, adminUrl)
        };
        Assert.Equal(HttpStatusCode.Redirect, (await client.PostAsync(adminUrl, new FormUrlEncodedContent(fields))).StatusCode);
        page = WebUtility.HtmlDecode(await client.GetStringAsync("/Information"));
        Assert.Contains("Entrada pela rua lateral.", page);
        Assert.Contains("Autocarro junto à estação.", page);
        Assert.Contains("Pedir a tarifa de grupo.", page);
        Assert.Contains("travelmode=transit&destination=" + Uri.EscapeDataString("Igreja de São Pedro, Praça, 2"), page);
        Assert.Contains("download=\"casamento.ics\"", page);
        using var response = await client.GetAsync("/Information/Calendar");
        response.EnsureSuccessStatusCode();
        Assert.Equal("text/calendar", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("casamento.ics", response.Content.Headers.ContentDisposition?.FileNameStar);
        var ics = await response.Content.ReadAsStringAsync();
        Assert.Contains("DTSTART:20270605T100000Z\r\n", ics);
        Assert.Contains("LOCATION:Igreja de São Pedro\\, Praça\\, 2\r\n", ics);
        Assert.Contains(wedding.ReceptionAddress, ics.Replace("\r\n ", ""));
        Assert.All(ics.Split("\r\n"), line => Assert.InRange(System.Text.Encoding.UTF8.GetByteCount(line), 0, 75));

        var form = WebUtility.HtmlDecode(await client.GetStringAsync(adminUrl));
        Assert.Contains("Entrada pela rua lateral.", form);
        fields["guidance[InformationParking]"] = "";
        fields["guidance[InformationTransport]"] = "Partida às 10h.";
        Assert.Equal(HttpStatusCode.Redirect, (await client.PostAsync(adminUrl, new FormUrlEncodedContent(fields))).StatusCode);
        page = WebUtility.HtmlDecode(await client.GetStringAsync("/Information"));
        Assert.DoesNotContain("Entrada pela rua lateral.", page);
        Assert.Contains("Partida às 10h.", page);
        Assert.Contains("Pedir a tarifa de grupo.", page);
    }

    [Fact]
    public async Task ProductionPagesAndHealthChecksWorkWithoutStartupSchemaChanges()
    {
        using var app = new TestApplication();
        using var client = app.Client();
        foreach (var route in new[] { "/", "/Information", "/Rsvp", "/Photos", "/health", "/health/live" })
        {
            var response = await client.GetAsync(route);
            Assert.True(response.IsSuccessStatusCode, $"{route}: {response.StatusCode}");
        }
    }

    [Fact]
    public async Task MissingDatabaseSchemaShowsARecoveryPageInsteadOfAnEmpty500()
    {
        using var app = new TestApplication(initializeSchema: false);
        using var client = app.Client();
        var response = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("Algo não correu como esperado", WebUtility.HtmlDecode(body));
        Assert.DoesNotContain("SqliteException", body);
        Assert.DoesNotContain("ConnectionStrings", body);
    }

    [Fact]
    public async Task DatabaseWithoutSchemaFailsReadinessWhileTheProcessRemainsLive()
    {
        using var app = new TestApplication(initializeSchema: false);
        using var client = app.Client();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/health")).StatusCode);
    }

    [Fact]
    public async Task MissingSeedSettingsFailReadiness()
    {
        using var app = new TestApplication();
        using var client = app.Client();
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.WeddingSettings.RemoveRange(db.WeddingSettings);
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/health")).StatusCode);
    }

    [Fact]
    public async Task NotFoundPageStillRendersWhenDatabaseTablesAreMissing()
    {
        using var app = new TestApplication(initializeSchema: false);
        using var client = app.Client();
        var response = await client.GetAsync("/pagina-inexistente");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains("Esta página já não está aqui", WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()));
    }

    [Fact]
    public async Task HttpUploadRequiresAntiforgeryAndAcceptsALargePhotoInSmallRequests()
    {
        using var app = new TestApplication();
        using var client = app.Client();
        var metadata = new BeginPhotoUploadRequest { FileName = "photo.jpg", ContentType = "image/jpeg", SizeBytes = 6 * 1024 * 1024 };
        var denied = await client.PostAsJsonAsync("/Photos/BeginUpload", metadata);
        Assert.Equal(HttpStatusCode.BadRequest, denied.StatusCode);
        var token = await AntiforgeryToken(client, "/Photos");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", token);
        var begin = await client.PostAsJsonAsync("/Photos/BeginUpload", metadata);
        Assert.Equal(HttpStatusCode.OK, begin.StatusCode);
        var ticket = (await begin.Content.ReadFromJsonAsync<PhotoUploadTicket>())!;
        for (long offset = 0; offset < metadata.SizeBytes; offset += ticket.ChunkSize)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/Photos/UploadChunk")
            {
                Content = new ByteArrayContent(new byte[ticket.ChunkSize])
            };
            request.Headers.Add("X-Upload-Token", ticket.Token);
            request.Headers.Add("X-Upload-Offset", offset.ToString());
            var chunk = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, chunk.StatusCode);
        }
        using var scope = app.Services.CreateScope();
        Assert.Equal(metadata.SizeBytes, (await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().PhotoUploads.SingleAsync()).SizeBytes);
    }

    [Fact]
    public async Task ProductionAdminCanLoginWithSecureCookies()
    {
        using var app = new TestApplication();
        using var client = app.Client();
        using (var scope = app.Services.CreateScope())
        {
            var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
            Assert.True((await roles.CreateAsync(new IdentityRole("Admin"))).Succeeded);
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = new ApplicationUser { UserName = "admin@example.test", Email = "admin@example.test", EmailConfirmed = true };
            Assert.True((await users.CreateAsync(user, "TestPassword!2027")).Succeeded);
            Assert.True((await users.AddToRoleAsync(user, "Admin")).Succeeded);
        }
        var token = await AntiforgeryToken(client, "/Admin/Login");
        var response = await client.PostAsync("/Admin/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["email"] = "admin@example.test", ["password"] = "TestPassword!2027", ["__RequestVerificationToken"] = token
        }));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains(response.Headers.GetValues("Set-Cookie"), cookie => cookie.Contains(".AspNetCore.Identity.Application=") && cookie.Contains("secure", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Admin/Dashboard/Index")).StatusCode);
    }

    internal static async Task<string> AntiforgeryToken(HttpClient client, string route)
    {
        var html = await client.GetStringAsync(route);
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        Assert.True(token.Success);
        return WebUtility.HtmlDecode(token.Groups[1].Value);
    }

    internal class TestApplication : WebApplicationFactory<Program>
    {
        private readonly SqliteConnection connection = new("Data Source=:memory:");
        private readonly bool schemaReady;
        private readonly IRsvpVerificationSender? verificationSender;
        private readonly TimeProvider? time;
        private readonly DbCommandInterceptor? queries;
        public IReadOnlyDictionary<string, string?> ConfigurationOverrides { get; init; } = new Dictionary<string, string?>();
        public Action<IServiceCollection>? ServicesOverride { get; init; }
        public TestApplication(bool initializeSchema = true, IRsvpVerificationSender? verificationSender = null, TimeProvider? time = null, DbCommandInterceptor? queries = null)
        {
            this.queries = queries;
            connection.Open();
            schemaReady = initializeSchema;
            this.verificationSender = verificationSender;
            this.time = time;
        }
        public HttpClient Client() => CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });

        protected override IHost CreateHost(IHostBuilder builder)
        {
            builder.ConfigureHostConfiguration(config => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Database:Provider"] = "SqlServer",
                ["ConnectionStrings:DefaultConnection"] = "Server=unused;Database=unused;User Id=unused;Password=unused;TrustServerCertificate=true"
            }));
            return base.CreateHost(builder);
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Database:Provider"] = "SqlServer",
                ["ConnectionStrings:DefaultConnection"] = "Server=unused;Database=unused;User Id=unused;Password=unused;TrustServerCertificate=true"
            }));
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(ConfigurationOverrides));
            builder.ConfigureServices(services =>
            {
                if (time != null)
                {
                    services.RemoveAll<TimeProvider>();
                    services.AddSingleton(time);
                }
                services.RemoveAll<ApplicationDbContext>();
                services.RemoveAll<DbContextOptions<ApplicationDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<ApplicationDbContext>>();
                services.AddDbContext<ApplicationDbContext>((provider, options) =>
                {
                    options.UseSqlite(connection);
                    options.AddInterceptors(provider.GetRequiredService<CasamentoTatianaDiogo.Services.PublicContentCacheInvalidationInterceptor>());
                    if (queries != null) options.AddInterceptors(queries);
                });
                services.RemoveAll<IGoogleDriveService>();
                services.AddSingleton<IGoogleDriveService, HttpDrive>();
                if (verificationSender != null)
                {
                    services.RemoveAll<IRsvpVerificationSender>();
                    services.AddSingleton(verificationSender);
                }
                if (schemaReady)
                {
                    using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
                    db.Database.EnsureCreated();
                    db.WeddingSettings.Add(new WeddingSettings());
                    db.PhotoUploadSettings.Add(new PhotoUploadSettings { IsEnabled = true, GoogleDriveFolderId = "test-folder" });
                    db.SaveChanges();
                }
                ServicesOverride?.Invoke(services);
            });
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) connection.Dispose();
        }
    }

    private class HttpDrive : IGoogleDriveService
    {
        public Task<DriveUploadSession> BeginUploadAsync(string name, string type, long size, string folder, CancellationToken ct) =>
            Task.FromResult(new DriveUploadSession("https://www.googleapis.com/upload/test", "test-id"));
        public Task<DriveChunkResult> UploadChunkAsync(string uri, string id, Stream stream, long offset, long length, long total, CancellationToken ct) =>
            Task.FromResult(new DriveChunkResult(offset + length, offset + length == total ? new DriveUploadResult(id, "https://drive.google.com/test") : null));
        public Task<DriveUploadResult> UploadAsync(Stream stream, string name, string type, string folder, CancellationToken ct) => throw new NotSupportedException();
    }
}
