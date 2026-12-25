using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CasamentoTatianaDiogo.Data;
using CasamentoTatianaDiogo.Services;
using CasamentoTatianaDiogo.Services.Interfaces;
using Google;
using Google.Apis.Auth.OAuth2.Requests;
using Google.Apis.Auth.OAuth2.Responses;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace CasamentoTatianaDiogo.Controllers.Admin;

[Authorize(Roles = "Admin")]
[Route("Admin/GoogleDrive/[action]")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class GoogleDriveController(GoogleDriveOAuthService oauth, IGoogleDriveFolders folders,
    IDataProtectionProvider protection, ApplicationDbContext db, TimeProvider time, ILogger<GoogleDriveController> logger) : Controller
{
    private const string Cookie = "Casamento.GoogleDrive.OAuth";
    private IDataProtector StateProtector => protection.CreateProtector("Casamento.GoogleDrive.OAuth.State.v1");
    private sealed record OAuthState(string UserId, string Nonce, string Verifier, string RedirectUri, DateTimeOffset ExpiresAt);
    private IActionResult Settings() => RedirectToAction("Settings", "PhotoAdmin");
    private CookieOptions CookieSettings() => new()
    {
        HttpOnly = true, Secure = Request.IsHttps, SameSite = SameSiteMode.Lax, IsEssential = true, Path = "/",
        MaxAge = TimeSpan.FromMinutes(10)
    };

    [HttpPost, ValidateAntiForgeryToken]
    public IActionResult Connect()
    {
        if (!oauth.IsConfigured)
        {
            TempData["Error"] = T("Configura o cliente OAuth do Google Drive no servidor para ligar uma conta pessoal.");
            return Settings();
        }
        var redirect = new Uri(oauth.RedirectUri!);
        if (!string.Equals(redirect.GetLeftPart(UriPartial.Authority), Request.Scheme + "://" + Request.Host, StringComparison.OrdinalIgnoreCase))
        {
            TempData["Error"] = T("Abre a aplicação pelo endereço configurado para a ligação ao Google Drive.");
            return Settings();
        }
        using var flow = oauth.CreateFlow();
        var request = (GoogleAuthorizationCodeRequestUrl)flow.CreateAuthorizationCodeRequest(oauth.RedirectUri!, out var verifier);
        var nonce = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        request.State = nonce;
        request.AccessType = "offline";
        var state = new OAuthState(User.FindFirstValue(ClaimTypes.NameIdentifier)!, nonce, verifier, oauth.RedirectUri!, time.GetUtcNow().AddMinutes(10));
        Response.Cookies.Append(Cookie, StateProtector.Protect(JsonSerializer.Serialize(state)), CookieSettings());
        return Redirect(request.Build().AbsoluteUri);
    }

    [HttpGet]
    public async Task<IActionResult> Callback(string? code, string? state, string? error, CancellationToken ct)
    {
        Response.Headers["Referrer-Policy"] = "no-referrer";
        var request = ReadState(state);
        Response.Cookies.Delete(Cookie, CookieSettings());
        if (request == null) return BadRequest(T("A ligação ao Google Drive expirou ou não é válida. Inicia novamente a ligação."));
        if (!string.IsNullOrEmpty(error) || string.IsNullOrWhiteSpace(code))
        {
            TempData["Error"] = T("A autorização do Google Drive foi cancelada. Podes tentar novamente.");
            return Settings();
        }
        try
        {
            using var flow = oauth.CreateFlow();
            var token = await flow.ExchangeCodeForTokenAsync(request.UserId, code, request.Verifier, request.RedirectUri, ct);
            await oauth.SaveAsync(request.UserId, token, ct);
            TempData["Success"] = T("Conta Google ligada. Prepara a pasta de fotografias para concluir a configuração.");
        }
        catch (Exception exception) when (Expected(exception))
        {
            logger.LogWarning("Google Drive connection failed ({FailureType}).", exception.GetType().Name);
            TempData["Error"] = T("Não foi possível ligar o Google Drive. Confirma a configuração e autoriza novamente o acesso.");
        }
        return Settings();
    }

    private OAuthState? ReadState(string? state)
    {
        if (!oauth.IsConfigured || string.IsNullOrEmpty(state) || !Request.Cookies.TryGetValue(Cookie, out var value)) return null;
        try
        {
            var request = JsonSerializer.Deserialize<OAuthState>(StateProtector.Unprotect(value));
            return request != null && request.UserId == User.FindFirstValue(ClaimTypes.NameIdentifier) &&
                request.ExpiresAt > time.GetUtcNow() && request.RedirectUri == oauth.RedirectUri &&
                CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(request.Nonce), Encoding.UTF8.GetBytes(state))
                ? request : null;
        }
        catch (Exception exception) when (exception is CryptographicException or JsonException) { return null; }
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> PrepareFolder(Guid connectionId, CancellationToken ct)
    {
        var connection = await oauth.StatusAsync(ct);
        if (!connection.Connected || connection.ConnectionId != connectionId) return BadRequest();
        var settings = await db.PhotoUploadSettings.AsNoTracking().FirstAsync(ct);
        try
        {
            var folder = await folders.CreatePhotoFolderAsync(ct);
            var current = await oauth.StatusAsync(ct);
            if (current.ConnectionId != connectionId) return Conflict();
            var updated = await db.PhotoUploadSettings.Where(x => x.Id == settings.Id && x.GoogleDriveFolderId == settings.GoogleDriveFolderId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.GoogleDriveFolderId, folder.Id), ct);
            if (updated != 1) return Conflict();
            TempData["Success"] = T("Pasta de fotografias preparada no teu Google Drive. Já podes ativar o envio.");
        }
        catch (Exception exception) when (Expected(exception))
        {
            logger.LogWarning("Google Drive folder setup failed ({FailureType}).", exception.GetType().Name);
            TempData["Error"] = T("Não foi possível preparar a pasta. Volta a ligar a conta Google e tenta novamente.");
        }
        return Settings();
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Disconnect(Guid connectionId, CancellationToken ct)
    {
        if (!await oauth.DisconnectAsync(connectionId, ct)) return Conflict();
        TempData["Success"] = T("Conta Google desligada da aplicação. As fotografias continuam guardadas no teu Google Drive.");
        return Settings();
    }

    private static bool Expected(Exception exception) => exception is TokenResponseException or GoogleApiException or HttpRequestException or
        OperationCanceledException or InvalidOperationException or DbUpdateException;
}
