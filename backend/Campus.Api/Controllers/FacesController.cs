
using Campus.Api.Data;
using Campus.Api.Dtos;
using Campus.Api.Models;
using Campus.Api.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Campus.Api.Controllers;

[ApiController]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class FacesController : ControllerBase
{
    private const int MaxFacesPerPerson = 10;

    private static readonly int[] AllowedDimensions =
    {
        128, 512
    };

    private const int MaxPhotosPerRequest = 5;

    // One shared client for the local Python embedding service.
    private static readonly HttpClient FaceService = new()
    {
        Timeout = TimeSpan.FromSeconds(90)
    };

    private readonly CampusDbContext _db;
    private readonly IConfiguration _configuration;

    public FacesController(
        CampusDbContext db,
        IConfiguration configuration)
    {
        _db = db;
        _configuration = configuration;
    }

    // POST api/persons/1/faces
    // Device-authenticated face enrollment.
    [RequireDeviceKey]
    [HttpPost("api/persons/{personId:int}/faces")]
    public async Task<ActionResult<FaceEmbeddingDto>> Enroll(
        int personId,
        EnrollFaceDto dto)
    {
        var person = await _db.Persons.FindAsync(personId);

        if (person is null)
            return NotFound(new
            {
                message = $"Person {personId} not found."
            });

        if (!AllowedDimensions.Contains(dto.Vector.Length))
        {
            return BadRequest(new
            {
                message = $"Vector must have {string.Join(" or ", AllowedDimensions)} numbers, got {dto.Vector.Length}."
            });
        }

        if (dto.Vector.Any(v =>
            float.IsNaN(v) || float.IsInfinity(v)))
        {
            return BadRequest(new
            {
                message = "Vector contains invalid numbers."
            });
        }

        var count = await _db.FaceEmbeddings
            .CountAsync(f => f.PersonId == personId);

        if (count >= MaxFacesPerPerson)
        {
            return BadRequest(new
            {
                message = $"This person already has {MaxFacesPerPerson} faces. Delete one first."
            });
        }

        var face = new FaceEmbedding
        {
            PersonId = personId,
            Vector = dto.Vector,
            ModelName = string.IsNullOrWhiteSpace(dto.ModelName)
                ? "ArcFace"
                : dto.ModelName.Trim()
        };

        _db.FaceEmbeddings.Add(face);
        await _db.SaveChangesAsync();

        return Ok(ToDto(face));
    }

    // GET api/persons/1/faces
    // Device-authenticated enrollment information.
    [RequireDeviceKey]
    [HttpGet("api/persons/{personId:int}/faces")]
    public async Task<ActionResult<List<FaceEmbeddingDto>>> GetForPerson(
        int personId)
    {
        if (!await _db.Persons.AnyAsync(
            p => p.Id == personId))
        {
            return NotFound(new
            {
                message = $"Person {personId} not found."
            });
        }

        var faces = await _db.FaceEmbeddings
            .AsNoTracking()
            .Where(f => f.PersonId == personId)
            .OrderBy(f => f.CreatedAt)
            .ToListAsync();

        return Ok(faces.Select(ToDto));
    }

    // GET api/persons/1/faces/list
    // Administrators see which faces are enrolled (no vectors).
    [Authorize(Roles = "Admin")]
    [HttpGet("api/persons/{personId:int}/faces/list")]
    public async Task<ActionResult<List<FaceEmbeddingDto>>> ListForAdmin(
        int personId)
    {
        if (!await _db.Persons.AnyAsync(p => p.Id == personId))
            return NotFound(new { message = $"Person {personId} not found." });

        var faces = await _db.FaceEmbeddings
            .AsNoTracking()
            .Where(f => f.PersonId == personId)
            .OrderBy(f => f.CreatedAt)
            .ToListAsync();

        return Ok(faces.Select(ToDto));
    }

    // POST api/persons/1/faces/from-photos
    // The admin dashboard sends photos; the local Python service
    // (enroll_service.py) turns each face into an ArcFace embedding,
    // and the embeddings are saved here. Photos are not stored.
    [Authorize(Roles = "Admin")]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(30_000_000)]
    [HttpPost("api/persons/{personId:int}/faces/from-photos")]
    public async Task<ActionResult<EnrollPhotosResultDto>> EnrollFromPhotos(
        int personId,
        EnrollPhotosDto dto)
    {
        var person = await _db.Persons.FindAsync(personId);
        if (person is null)
            return NotFound(new { message = $"Person {personId} not found." });

        if (dto.Images is null ||
            dto.Images.Count == 0 ||
            dto.Images.Count > MaxPhotosPerRequest)
        {
            return BadRequest(new
            {
                message = $"Send between 1 and {MaxPhotosPerRequest} photos."
            });
        }

        var existing = await _db.FaceEmbeddings
            .CountAsync(f => f.PersonId == personId);

        if (existing >= MaxFacesPerPerson)
        {
            return BadRequest(new
            {
                message = $"This person already has {MaxFacesPerPerson} faces. Delete one first."
            });
        }

        var deviceKey = _configuration["Security:DeviceApiKey"];
        if (string.IsNullOrWhiteSpace(deviceKey))
            return StatusCode(500, new { message = "Device key is not configured on the server." });

        var serviceUrl = (_configuration["FaceService:Url"] ?? "http://127.0.0.1:5300")
            .TrimEnd('/');

        EmbedResponse? embedded;
        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Post, $"{serviceUrl}/embed")
            {
                // StringContent sends a Content-Length header; the Python
                // service needs it (JsonContent would stream the body chunked).
                Content = new StringContent(
                    JsonSerializer.Serialize(new { images = dto.Images }),
                    Encoding.UTF8,
                    "application/json")
            };
            request.Headers.Add("X-Device-Key", deviceKey);

            using var response = await FaceService.SendAsync(
                request, HttpContext.RequestAborted);

            if (!response.IsSuccessStatusCode)
            {
                return StatusCode(502, new
                {
                    message = $"Face service refused the photos (HTTP {(int)response.StatusCode})."
                });
            }

            embedded = await response.Content.ReadFromJsonAsync<EmbedResponse>(
                cancellationToken: HttpContext.RequestAborted);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            return StatusCode(503, new
            {
                message = "Face service is not running. Start enroll_service.py on this computer and try again."
            });
        }

        var results = new List<EnrollPhotoResultDto>();
        int saved = 0;
        var serviceResults = embedded?.Results ?? new();

        for (int i = 0; i < dto.Images.Count; i++)
        {
            var r = i < serviceResults.Count ? serviceResults[i] : null;

            if (r is null || !r.Ok || r.Vector is null)
            {
                results.Add(new EnrollPhotoResultDto
                {
                    Index = i,
                    Saved = false,
                    Reason = r?.Reason ?? "No result for this photo."
                });
                continue;
            }

            if (r.Vector.Length != 512 ||
                r.Vector.Any(v => float.IsNaN(v) || float.IsInfinity(v)))
            {
                results.Add(new EnrollPhotoResultDto
                {
                    Index = i, Saved = false, Reason = "Face service returned an invalid embedding."
                });
                continue;
            }

            if (existing + saved >= MaxFacesPerPerson)
            {
                results.Add(new EnrollPhotoResultDto
                {
                    Index = i, Saved = false,
                    Reason = $"Limit of {MaxFacesPerPerson} faces reached."
                });
                continue;
            }

            _db.FaceEmbeddings.Add(new FaceEmbedding
            {
                PersonId = personId,
                Vector = r.Vector,
                ModelName = "ArcFace"
            });
            saved++;
            results.Add(new EnrollPhotoResultDto
            {
                Index = i, Saved = true, Quality = r.Quality
            });
        }

        if (saved > 0)
            await _db.SaveChangesAsync();

        return Ok(new EnrollPhotosResultDto
        {
            Saved = saved,
            TotalFaces = existing + saved,
            Results = results
        });
    }

    private sealed class EmbedResponse
    {
        public List<EmbedResult> Results { get; set; } = new();
    }

    private sealed class EmbedResult
    {
        public bool Ok { get; set; }
        public string? Reason { get; set; }
        public double? Quality { get; set; }
        public float[]? Vector { get; set; }
    }

    // DELETE api/faces/5
    // Only administrators may remove face enrollments.
    [Authorize(Roles = "Admin")]
    [ValidateAntiForgeryToken]
    [HttpDelete("api/faces/{id:int}")]
    public async Task<IActionResult> Delete(int id)
    {
        var face = await _db.FaceEmbeddings.FindAsync(id);

        if (face is null)
            return NotFound(new
            {
                message = $"Face {id} not found."
            });

        _db.FaceEmbeddings.Remove(face);
        await _db.SaveChangesAsync();

        return NoContent();
    }

    // GET api/faces/gallery?modelName=ArcFace
    // Sensitive biometric vectors are available
    // only to authenticated AI devices.
    [RequireDeviceKey]
    [HttpGet("api/faces/gallery")]
    public async Task<ActionResult<List<FaceGalleryItemDto>>> Gallery(
        [FromQuery] string modelName = "ArcFace")
    {
        var items = await _db.FaceEmbeddings
            .AsNoTracking()
            .Where(f =>
                f.ModelName == modelName &&
                f.Person.IsActive)
            .Select(f => new FaceGalleryItemDto
            {
                EmbeddingId = f.Id,
                PersonId = f.PersonId,
                FullName = f.Person.FullName,
                PersonType = f.Person.Type.ToString(),
                Vector = f.Vector
            })
            .ToListAsync();

        return Ok(items);
    }

    private static FaceEmbeddingDto ToDto(
        FaceEmbedding f) => new()
    {
        Id = f.Id,
        PersonId = f.PersonId,
        ModelName = f.ModelName,
        Dimensions = f.Vector.Length,
        CreatedAt = f.CreatedAt
    };
}
