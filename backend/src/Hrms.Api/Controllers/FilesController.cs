using Hrms.Application.Common;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hrms.Api.Security;
using Hrms.Application.Abstractions.Persistence;
using Hrms.Application.Abstractions.Security;
using Hrms.Application.Abstractions.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Hrms.Api.Controllers;

[ApiController]
[Route("api/files")]
[Authorize]
[OptOutPermission]
[Tags("Files")]
public sealed class FilesController : ControllerBase
{
    private readonly IWebHostEnvironment _env;
    private readonly IConfiguration _config;
    private readonly ILogger<FilesController> _logger;
    private readonly ITenantContext? _tenantContext;
    private readonly ICurrentUser? _currentUser;
    private readonly IUnitOfWork? _uow;

    public FilesController(
        IWebHostEnvironment env,
        IConfiguration config,
        ILogger<FilesController> logger,
        ITenantContext? tenantContext = null,
        ICurrentUser? currentUser = null,
        IUnitOfWork? uow = null)
    {
        _uow = uow;
        _env = env;
        _config = config;
        _logger = logger;
        _tenantContext = tenantContext;
        _currentUser = currentUser;
    }

    [HttpPost("upload")]
    [Consumes("multipart/form-data")]
    public async Task<IActionResult> Upload(
        IFormFile? file,
        [FromQuery] string? companyCode = null,
        [FromQuery] string? userId = null,
        CancellationToken ct = default)
    {
        if (file == null || file.Length == 0)
        {
            return BadRequest(new { message = "No file was uploaded." });
        }

        // Strict limit: at most 2 MB across the entire project
        const long maxSizeBytes = 2 * 1024 * 1024;
        if (file.Length > maxSizeBytes)
        {
            return BadRequest(new { message = "File size exceeds the maximum limit of 2MB." });
        }

        var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
        // Allowed formats: PDF, JPG, PNG only (up to 2MB)
        var allowedExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".pdf", ".jpg", ".jpeg", ".png"
        };
        if (string.IsNullOrWhiteSpace(ext) || !allowedExtensions.Contains(ext))
        {
            return BadRequest(new { message = $"File format '{ext}' is not supported. Allowed formats are PDF, JPG, and PNG only (up to 2MB)." });
        }

        if (string.Equals(userId, "company-logo", StringComparison.OrdinalIgnoreCase) &&
            ext is not (".png" or ".jpg" or ".jpeg"))
        {
            return BadRequest(new { message = "Company logo must be a PNG or JPG image (up to 2MB)." });
        }

        var header = new byte[8];
        await using (var content = file.OpenReadStream())
        {
            var read = await content.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, ct);
            if (!FileSignature.Matches(header.AsSpan(0, read), ext))
            {
                return BadRequest(new { message = $"This file is not a real {ext.TrimStart('.').ToUpperInvariant()} file. Please choose another one." });
            }
        }

        // The folder always comes from the caller's own session; the companyCode query value is ignored.
        var sanitizedCompanyCode = CompanyFolder();

        // Employees upload into their own folder. HR may name a folder, for example during onboarding.
        var effectiveUserId = !string.IsNullOrWhiteSpace(userId) && _currentUser?.IsHrOrAdmin() == true
            ? userId.Trim()
            : _currentUser?.UserId?.ToString() ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? "onboarding";
        var sanitizedUserId = Regex.Replace(effectiveUserId, @"[^a-zA-Z0-9_\-]", "");
        if (string.IsNullOrWhiteSpace(sanitizedUserId)) sanitizedUserId = "onboarding";

        // Generate clean unique file name
        var uniqueFileName = $"{Guid.NewGuid():N}{ext}";
        var folder = $"{sanitizedCompanyCode}/{sanitizedUserId}";

        // Save local backup copy on disk so file is NEVER lost
        var uploadsFolder = Path.Combine(_env.ContentRootPath, "uploads", sanitizedCompanyCode, sanitizedUserId);
        if (!Directory.Exists(uploadsFolder))
        {
            Directory.CreateDirectory(uploadsFolder);
        }
        var localFilePath = Path.Combine(uploadsFolder, uniqueFileName);

        await using (var fileStream = new FileStream(localFilePath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            await file.CopyToAsync(fileStream, ct);
        }

        // Read file bytes for Cloudinary upload
        var fileBytes = await System.IO.File.ReadAllBytesAsync(localFilePath, ct);

        // Cloudinary upload integration
        var cloudName = _config["Cloudinary:CloudName"];
        var apiKey = _config["Cloudinary:ApiKey"];
        var apiSecret = _config["Cloudinary:ApiSecret"];
        var uploadPreset = _config["Cloudinary:UploadPreset"];

        string? cloudinaryUrl = null;
        try
        {
            // 1. Try Signed Upload if ApiKey and ApiSecret are available
            if (!string.IsNullOrWhiteSpace(cloudName) && !string.IsNullOrWhiteSpace(apiKey) && !string.IsNullOrWhiteSpace(apiSecret))
            {
                var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
                var publicId = Path.GetFileNameWithoutExtension(uniqueFileName);

                var toSign = $"folder={folder}&public_id={publicId}&timestamp={timestamp}{apiSecret}";
                using var sha1 = SHA1.Create();
                var hash = sha1.ComputeHash(Encoding.UTF8.GetBytes(toSign));
                var signature = BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();

                using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
                using var form = new MultipartFormDataContent();
                var byteContent = new ByteArrayContent(fileBytes);
                form.Add(byteContent, "file", file.FileName);
                form.Add(new StringContent(apiKey), "api_key");
                form.Add(new StringContent(timestamp), "timestamp");
                form.Add(new StringContent(folder), "folder");
                form.Add(new StringContent(publicId), "public_id");
                form.Add(new StringContent(signature), "signature");

                var endpoint = $"https://api.cloudinary.com/v1_1/{cloudName}/auto/upload";

                var response = await client.PostAsync(endpoint, form, ct);
                if (response.IsSuccessStatusCode)
                {
                    var responseJson = await response.Content.ReadAsStringAsync(ct);
                    using var doc = JsonDocument.Parse(responseJson);
                    if (doc.RootElement.TryGetProperty("secure_url", out var secUrl))
                    {
                        cloudinaryUrl = secUrl.GetString();
                        _logger.LogInformation("Cloudinary upload finished.");
                    }
                }
                else
                {
                    var errContent = await response.Content.ReadAsStringAsync(ct);
                    _logger.LogWarning("Cloudinary signed upload returned status {Status}: {Reason} - {Error}", response.StatusCode, response.ReasonPhrase, errContent);
                }
            }
            // 2. Try Unsigned Upload preset if signed was not possible or preset configured
            else if (!string.IsNullOrWhiteSpace(cloudName) && !string.IsNullOrWhiteSpace(uploadPreset))
            {
                using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
                using var form = new MultipartFormDataContent();
                var byteContent = new ByteArrayContent(fileBytes);
                form.Add(byteContent, "file", file.FileName);
                form.Add(new StringContent(uploadPreset), "upload_preset");
                form.Add(new StringContent(folder), "folder");

                var endpoint = $"https://api.cloudinary.com/v1_1/{cloudName}/auto/upload";
                var response = await client.PostAsync(endpoint, form, ct);
                if (response.IsSuccessStatusCode)
                {
                    var responseJson = await response.Content.ReadAsStringAsync(ct);
                    using var doc = JsonDocument.Parse(responseJson);
                    if (doc.RootElement.TryGetProperty("secure_url", out var secUrl))
                    {
                        cloudinaryUrl = secUrl.GetString();
                        _logger.LogInformation("Cloudinary unsigned upload finished.");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Cloudinary upload encountered an exception; falling back to reliable local server URL.");
        }

        // If Cloudinary succeeded, use Cloudinary CDN URL; otherwise use safe local server download endpoint
        var localDownloadUrl = $"/api/files/download/{sanitizedCompanyCode}/{sanitizedUserId}/{uniqueFileName}";
        var finalUrl = !string.IsNullOrWhiteSpace(cloudinaryUrl) ? cloudinaryUrl : localDownloadUrl;

        return Ok(new
        {
            fileName = file.FileName,
            storedName = uniqueFileName,
            url = finalUrl,
            cloudinaryUrl = cloudinaryUrl,
            localPath = localDownloadUrl,
            size = $"{file.Length / 1024} KB"
        });
    }

    // Browsers cannot attach a token to <img> requests, so images stay readable by their full, unguessable
    // generated name. Everything else (contracts, IDs, payslips) needs a signed-in user with a right to the file.
    [HttpGet("download/{fileName}")]
    [AllowAnonymous]
    public Task<IActionResult> Download(string fileName, CancellationToken ct) => DownloadCoreAsync(null, null, fileName, ct);

    [HttpGet("download/{companyCode}/{userId}/{fileName}")]
    [AllowAnonymous]
    public Task<IActionResult> DownloadTenant(string companyCode, string userId, string fileName, CancellationToken ct) =>
        DownloadCoreAsync(companyCode, userId, fileName, ct);

    private async Task<IActionResult> DownloadCoreAsync(string? companyCode, string? userId, string fileName, CancellationToken ct)
    {
        var name = Path.GetFileName(fileName);
        if (string.IsNullOrWhiteSpace(name) || !SafeFileName.IsMatch(name))
        {
            return NotFound(new { message = "File not found." });
        }

        var path = FindUpload(companyCode, userId, name);
        var isPublicImage = GeneratedImageName.IsMatch(name);
        if (!isPublicImage)
        {
            if (User.Identity?.IsAuthenticated != true)
            {
                return Unauthorized();
            }

            if (path is null || !await CanReadAsync(path, name, ct))
            {
                return NotFound(new { message = "File not found." });
            }
        }

        return path is null ? NotFound(new { message = "File not found." }) : ServeFile(path, name);
    }

    private static readonly Regex SafeFileName = new(@"^[^*?<>:""|/\\]+$", RegexOptions.Compiled);
    private static readonly Regex GeneratedImageName = new(@"^[0-9a-f]{32}\.(png|jpg|jpeg)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private string UploadsRoot => Path.Combine(_env.ContentRootPath, "uploads");

    /// <summary>Finds an upload by exact name: in the given folder, or anywhere for older links that hold only the name.</summary>
    private string? FindUpload(string? companyCode, string? userId, string name)
    {
        if (companyCode is not null && userId is not null)
        {
            var exact = Path.Combine(
                UploadsRoot,
                Regex.Replace(companyCode, @"[^a-zA-Z0-9_\-]", ""),
                Regex.Replace(userId, @"[^a-zA-Z0-9_\-]", ""),
                name);
            return System.IO.File.Exists(exact) ? exact : null;
        }

        return Directory.Exists(UploadsRoot)
            ? Directory.EnumerateFiles(UploadsRoot, name, SearchOption.AllDirectories).FirstOrDefault()
            : null;
    }

    private async Task<bool> CanReadAsync(string path, string name, CancellationToken ct)
    {
        if (_currentUser is null)
        {
            return false;
        }

        if (User.IsInRole("Super Admin") || User.IsInRole("SuperAdmin"))
        {
            return true;
        }

        // uploads/{companyCode}/{uploaderId}/{file}: never cross companies.
        var parts = Path.GetRelativePath(UploadsRoot, path).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (parts.Length != 3 || !string.Equals(parts[0], CompanyFolder(), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (_currentUser.IsHrOrAdmin() || string.Equals(parts[1], _currentUser.UserId?.ToString(), StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var employeeId = _currentUser.EmployeeId ?? Guid.Empty;
        return _uow is not null && await _uow.Documents.AnyAsync(
            _uow.Documents.Query().Where(d =>
                d.FileUrl != null && d.FileUrl.EndsWith(name) &&
                (d.IsCompanyDocument || (employeeId != Guid.Empty && d.EmployeeId == employeeId))),
            ct);
    }

    private string CompanyFolder()
    {
        var folder = Regex.Replace(_tenantContext?.Tenant?.Code ?? string.Empty, @"[^a-zA-Z0-9_\-]", "");
        return string.IsNullOrWhiteSpace(folder) ? "HRNEXUS" : folder;
    }

    private IActionResult ServeFile(string filePath, string fileName)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        var contentType = ext switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".webp" => "image/webp",
            ".svg" => "image/svg+xml",
            ".pdf" => "application/pdf",
            ".doc" => "application/msword",
            ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            _ => "application/octet-stream"
        };

        var bytes = System.IO.File.ReadAllBytes(filePath);
        return File(bytes, contentType, fileName);
    }
}
