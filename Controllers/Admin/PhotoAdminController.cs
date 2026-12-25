#region References

using CasamentoTatianaDiogo.Data;
using CasamentoTatianaDiogo.Models;
using CasamentoTatianaDiogo.Services;
using CasamentoTatianaDiogo.Services.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using static CasamentoTatianaDiogo.Services.AdminFilterOptions;

#endregion

namespace CasamentoTatianaDiogo.Controllers.Admin
{
    [Authorize(Roles = "Admin")]
    [Route("Admin/Photos/[action]/{id?}")]
    public class PhotoAdminController(ApplicationDbContext db, WeddingClock clock, GoogleDriveOAuthService oauth, IGoogleDriveFolders folders) : Controller
    {
        #region Controller - General Methods

        public async Task<IActionResult> Index()
        {
            var page = new AdminQueryPage<PhotoUpload>(this, db.PhotoUploads.AsNoTracking(), T("Convidado, Ficheiro ou Notas"));
            var types = await db.PhotoUploads.Select(x => x.ContentType).Distinct().OrderBy(x => x).ToListAsync(page.Cancellation);

            page.Select("type", "Formato", States(types), value => p => p.ContentType == value);

            var from = page.Date("from", T("Envio (Hora de Lisboa) Desde"));
            var until = page.Date("until", T("Envio (Hora de Lisboa) Até"));

            if (from > until)
                page.InvalidDates();

            if (from.HasValue && from > DateOnly.MinValue)
            {
                var start = clock.StartOfDayUtc(from.Value);

                page.Where(p => p.UploadedAt >= start);
            }

            if (until.HasValue && until < DateOnly.MaxValue)
            {
                var end = clock.StartOfDayUtc(until.Value.AddDays(1));

                page.Where(p => p.UploadedAt < end);
            }

            var query = await page.BuildAsync(q => q.OrderByDescending(p => p.UploadedAt).ThenByDescending(p => p.Id), p => new { p.Id, p.GuestName, p.OriginalFileName, p.Notes }, p => p.Id, p => $"{p.GuestName} {p.OriginalFileName} {p.Notes}");

            return View("~/Views/Admin/Photos/Index.cshtml", await query.ToListAsync(page.Cancellation));
        }

        public async Task<IActionResult> Settings() => await SettingsView(await db.PhotoUploadSettings.FirstAsync());

        private async Task<IActionResult> SettingsView(PhotoUploadSettings model)
        {
            ViewData["DriveConnection"] = await oauth.StatusAsync(HttpContext.RequestAborted);
            return View("~/Views/Admin/Photos/Settings.cshtml", model);
        }

        #endregion

        #region Controller - POST Methods

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Settings(PhotoUploadSettings m)
        {
            if (oauth.IsSelected && m.IsEnabled && ModelState.IsValid)
            {
                var connection = await oauth.StatusAsync(HttpContext.RequestAborted);
                if (!connection.Connected)
                    ModelState.AddModelError("", T("Liga a conta Google e prepara a pasta antes de ativar o envio de fotografias."));
                else if (string.IsNullOrWhiteSpace(m.GoogleDriveFolderId))
                    ModelState.AddModelError(nameof(m.GoogleDriveFolderId), T("Prepara a pasta de fotografias antes de ativar o envio."));
                else
                {
                    try { await folders.GetFolderAsync(m.GoogleDriveFolderId.Trim(), HttpContext.RequestAborted); }
                    catch (Exception exception) when (exception is Google.GoogleApiException or Google.Apis.Auth.OAuth2.Responses.TokenResponseException or HttpRequestException or InvalidOperationException)
                    {
                        ModelState.AddModelError(nameof(m.GoogleDriveFolderId), T("A aplicação não tem acesso de escrita a esta pasta. Usa a pasta preparada pela aplicação ou volta a ligar a conta Google."));
                    }
                }
            }
            if (!ModelState.IsValid)
                return await SettingsView(m);

            m.GoogleDriveFolderId = m.GoogleDriveFolderId?.Trim();

            db.Update(m);

            await db.SaveChangesAsync();

            return RedirectToAction(nameof(Settings));
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Delete(int id)
        {
            var x = await db.PhotoUploads.FindAsync(id);

            if (x != null)
            {
                db.Remove(x);

                await db.SaveChangesAsync();
            }

            return RedirectToAction(nameof(Index));
        }

        #endregion
    }
}
