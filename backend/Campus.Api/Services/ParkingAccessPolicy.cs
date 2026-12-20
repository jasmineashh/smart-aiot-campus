using Campus.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Campus.Api.Services;

public sealed record AccessEligibility(string Status, Guid? VehicleId = null, string? OwnerId = null)
{
    public bool Eligible => Status == "Eligible" && VehicleId.HasValue && !string.IsNullOrWhiteSpace(OwnerId);
}

public sealed record VehicleAccessRecord(Guid Id, string DisplayPlate, string? NormalizedPlate,
    bool Approved, string ApprovalStatus, bool OwnerActive, bool OwnerRoleEligible, string OwnerId);

public interface IParkingAccessPolicy
{
    Task<AccessEligibility> EvaluateAsync(string registration, Guid zoneId, CancellationToken ct);
    Task<bool> IsActiveAdministratorAsync(string userId, CancellationToken ct);
}

public sealed class EfParkingAccessPolicy(CampusDbContext db) : IParkingAccessPolicy
{
    public static AccessEligibility EvaluateRecords(string registration, bool zoneActive,
        string? zoneType, IReadOnlyList<VehicleAccessRecord> records, bool catalogOverflow = false)
    {
        string normalized = LicensePlateService.NormalizePlate(registration);
        if (normalized.Length == 0 || !string.Equals(normalized, registration, StringComparison.Ordinal))
            return new("ReviewInvalidPlate");
        if (!zoneActive) return new("DeniedInactiveZone");
        // Residential/staff access policies are not represented by current parking schema.
        if (zoneType != "Public") return new("ReviewZonePolicy");
        if (catalogOverflow) return new("ReviewCatalogCapacity");
        var matches = records.Where(v => v.NormalizedPlate == normalized ||
            LicensePlateService.NormalizePlate(v.DisplayPlate) == normalized).ToArray();
        if (matches.Length == 0) return new("DeniedUnregistered");
        if (matches.Length != 1) return new("ReviewConflictingVehicles");
        var row = matches[0];
        if (row.NormalizedPlate != normalized || LicensePlateService.NormalizePlate(row.DisplayPlate) != normalized)
            return new("ReviewInconsistentRegistration");
        if (!row.Approved || row.ApprovalStatus != "Approved")
            return new("DeniedUnapproved");
        if (!row.OwnerActive || !row.OwnerRoleEligible || string.IsNullOrWhiteSpace(row.OwnerId))
            return new("DeniedInactiveOrIneligibleOwner");
        return new("Eligible", row.Id, row.OwnerId);
    }

    public async Task<AccessEligibility> EvaluateAsync(string registration, Guid zoneId, CancellationToken ct)
    {
        var normalized = LicensePlateService.NormalizePlate(registration);
        if (normalized.Length == 0 || normalized != registration) return new("ReviewInvalidPlate");
        var zone = await db.ParkingZones.AsNoTracking().Where(z => z.Id == zoneId)
            .Select(z => new { z.IsActive, z.ZoneType }).SingleOrDefaultAsync(ct);
        if (zone is null || !zone.IsActive) return new("DeniedInactiveZone");
        if (zone.ZoneType != "Public") return new("ReviewZonePolicy");

        // Bounded read-only scan covers legacy and inconsistent normalized/display
        // registrations. Fail closed rather than silently excluding a conflict.
        var rows = await db.Vehicles.AsNoTracking().OrderBy(v => v.Id).Take(5001)
            .Select(v => new VehicleAccessRecord(v.Id, v.PlateNumber, v.NormalizedPlateNumber,
                v.IsApproved, v.ApprovalStatus, v.Owner.IsActive,
                db.UserRoles.Any(ur => ur.UserId == v.OwnerId && db.Roles.Any(r => r.Id == ur.RoleId &&
                    (r.NormalizedName == "STUDENT" || r.NormalizedName == "PROFESSOR" || r.NormalizedName == "STAFF"))), v.OwnerId))
            .ToListAsync(ct);
        return EvaluateRecords(normalized, zone.IsActive, zone.ZoneType, rows, rows.Count > 5000);
    }

    public Task<bool> IsActiveAdministratorAsync(string userId, CancellationToken ct) =>
        db.Users.AsNoTracking().AnyAsync(u => u.Id == userId && u.IsActive &&
            db.UserRoles.Any(ur => ur.UserId == u.Id &&
                db.Roles.Any(r => r.Id == ur.RoleId && r.NormalizedName == "ADMIN")), ct);
}
