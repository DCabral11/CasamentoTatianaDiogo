namespace CasamentoTatianaDiogo.Services.Interfaces;

public record DriveFolder(string Id, string Name);
public interface IGoogleDriveFolders
{
    Task<DriveFolder> CreatePhotoFolderAsync(CancellationToken ct);
    Task<DriveFolder> GetFolderAsync(string folderId, CancellationToken ct);
}
