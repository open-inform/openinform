using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using OpenInform.Data;
using OpenInform.Data.Entities;
using OpenInform.Server.Security;

namespace OpenInform.Server.Services;

public sealed record UplinkBoxEnrollmentRequest(string? Name, string? EventUrl);

public sealed record UplinkBoxEnrollmentResponse(
    Guid BoxId,
    string KeyId,
    string Secret,
    string EventUrl);

public sealed record UplinkBoxKeyStatus(
    string KeyId,
    string State,
    DateTime CreatedAt,
    DateTime? LastUsedAt,
    DateTime? RevokedAt);

public sealed record UplinkBoxStatus(
    Guid BoxId,
    string Name,
    string EventUrl,
    DateTime CreatedAt,
    DateTime? DisabledAt,
    IReadOnlyList<UplinkBoxKeyStatus> Keys);

public sealed record UplinkBoxResult(
    UplinkResult Result,
    UplinkBoxEnrollmentResponse? Enrollment = null);

public sealed class UplinkBoxService(
    OpenInformDbContext db,
    ISecretProtector protector,
    TimeProvider time,
    ILogger<UplinkBoxService> logger)
{
    public const string Active = "active";
    public const string Retiring = "retiring";
    public const string Revoked = "revoked";

    public async Task<IReadOnlyList<UplinkBoxStatus>> ListAsync(CancellationToken ct)
    {
        var boxes = await db.UplinkBoxes.AsNoTracking().Include(b => b.Keys)
            .OrderBy(b => b.CreatedAt).ToListAsync(ct);
        return boxes.Select(b => new UplinkBoxStatus(
            b.Id,
            b.Name,
            b.EventUrl,
            b.CreatedAt,
            b.DisabledAt,
            b.Keys.OrderBy(k => k.CreatedAt).Select(k => new UplinkBoxKeyStatus(
                k.KeyId, k.State, k.CreatedAt, k.LastUsedAt, k.RevokedAt)).ToList())).ToList();
    }

    public Task<UplinkBoxResult> CreateAsync(UplinkBoxEnrollmentRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Length > 128
            || !TryValidateEventUrl(request.EventUrl))
        {
            return Task.FromResult(new UplinkBoxResult(new UplinkResult(
                StatusCodes.Status400BadRequest,
                "Name and an HTTPS /api/uplink-events URL are required")));
        }

        var box = new UplinkBox
        {
            Id = Guid.NewGuid(),
            Name = request.Name.Trim(),
            EventUrl = request.EventUrl!,
            CreatedAt = time.GetUtcNow().UtcDateTime,
        };
        db.UplinkBoxes.Add(box);
        return EnrollNewKeyAsync(box, ct);
    }

    public async Task<UplinkBoxResult> RotateAsync(Guid boxId, CancellationToken ct)
    {
        var box = await db.UplinkBoxes.Include(b => b.Keys)
            .SingleOrDefaultAsync(b => b.Id == boxId, ct);
        if (box is null)
            return new UplinkBoxResult(new UplinkResult(StatusCodes.Status404NotFound, "Box not found"));
        if (box.DisabledAt is not null)
            return new UplinkBoxResult(new UplinkResult(StatusCodes.Status409Conflict, "Box is disabled"));

        foreach (var key in box.Keys.Where(k => k.State == Active))
            key.State = Retiring;
        return await EnrollNewKeyAsync(box, ct);
    }

    public async Task<UplinkResult> RevokeAsync(Guid boxId, string keyId, CancellationToken ct)
    {
        var key = await db.UplinkBoxKeys.SingleOrDefaultAsync(
            k => k.BoxId == boxId && k.KeyId == keyId, ct);
        if (key is null)
            return new UplinkResult(StatusCodes.Status404NotFound, "Key not found");
        if (key.State != Revoked)
        {
            key.State = Revoked;
            key.RevokedAt = time.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            logger.LogInformation("Revoked uplink key {KeyId} for box {BoxId}", key.KeyId, key.BoxId);
        }
        return new UplinkResult(StatusCodes.Status200OK);
    }

    public async Task<UplinkResult> DisableAsync(Guid boxId, CancellationToken ct)
    {
        var box = await db.UplinkBoxes.Include(b => b.Keys)
            .SingleOrDefaultAsync(b => b.Id == boxId, ct);
        if (box is null)
            return new UplinkResult(StatusCodes.Status404NotFound, "Box not found");
        if (box.DisabledAt is null)
        {
            var now = time.GetUtcNow().UtcDateTime;
            box.DisabledAt = now;
            foreach (var key in box.Keys.Where(k => k.State != Revoked))
            {
                key.State = Revoked;
                key.RevokedAt = now;
            }
            await db.SaveChangesAsync(ct);
            logger.LogInformation("Disabled uplink box {BoxId} and revoked its keys", box.Id);
        }
        return new UplinkResult(StatusCodes.Status200OK);
    }

    private async Task<UplinkBoxResult> EnrollNewKeyAsync(UplinkBox box, CancellationToken ct)
    {
        var secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var key = new UplinkBoxKey
        {
            BoxId = box.Id,
            KeyId = Guid.NewGuid().ToString("N"),
            ProtectedSecret = protector.Protect(secret),
            State = Active,
            CreatedAt = time.GetUtcNow().UtcDateTime,
        };
        db.UplinkBoxKeys.Add(key);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Enrolled uplink key {KeyId} for box {BoxId}", key.KeyId, key.BoxId);
        return new UplinkBoxResult(
            new UplinkResult(StatusCodes.Status200OK),
            new UplinkBoxEnrollmentResponse(box.Id, key.KeyId, secret, box.EventUrl));
    }

    private static bool TryValidateEventUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && string.IsNullOrEmpty(uri.UserInfo)
        && string.IsNullOrEmpty(uri.Query)
        && string.IsNullOrEmpty(uri.Fragment)
        && uri.AbsolutePath == "/api/uplink-events";
}
