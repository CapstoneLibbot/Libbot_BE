using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using LiBot.Api.Authentication;
using LiBot.Api.Filters;
using LiBot.Api.Hubs;
using LiBot.Application.Interfaces;
using LiBot.Application.Models.Authentication;
using LiBot.Application.Services;
using LiBot.Domain.Enums;
using LiBot.Domain.Robot;
using LiBot.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace LiBot.Api.Controllers;

/// <summary>Ghép nối thiết bị Mobile gắn trên Robot và cung cấp API chuẩn hóa cho ứng dụng Mobile.</summary>
[ApiController]
[WrapBaseResponse]
public sealed class MobileController(
    LiBotDbContext db,
    IRobotSessionRegistry sessions,
    IHubContext<RobotHub> hub,
    IOptions<JwtOptions> jwtOptions) : ControllerBase
{
    private const int PairingCodeTtlMinutes = 5;
    private const int MobileTokenTtlMinutes = 30;

    public sealed record MobilePairRequest(string PairingCode, string? DeviceName = null);
    public sealed record MobileTokenRequest(Guid DeviceId, string DeviceSecret);

    /// <summary>Kiểm tra trạng thái ghép nối thiết bị Mobile của robot (dùng cho Web Admin).</summary>
    [HttpGet("api/robots/{robotId:guid}/mobile-device")]
    [Authorize(Policy = AuthPolicies.LibraryManagement)]
    public async Task<IActionResult> GetMobileDeviceStatus(Guid robotId, CancellationToken cancellationToken)
    {
        var robotExists = await db.Robots.AsNoTracking().AnyAsync(r => r.Id == robotId, cancellationToken);
        if (!robotExists) return NotFound(new { message = "Không tìm thấy robot." });

        var paired = await db.MobileDevices.AsNoTracking()
            .Where(d => d.RobotId == robotId && d.RevokedAtUtc == null && d.PairedAtUtc != null && d.SecretHash != null)
            .OrderByDescending(d => d.PairedAtUtc)
            .Select(d => new { d.Id, d.DeviceName, d.PairedAtUtc })
            .FirstOrDefaultAsync(cancellationToken);

        return Ok(new
        {
            isPaired = paired is not null,
            deviceId = paired?.Id,
            deviceName = paired?.DeviceName,
            pairedAtUtc = paired?.PairedAtUtc,
        });
    }

    /// <summary>Tạo mã ghép nối 6 chữ số (hiệu lực 5 phút) cho robot.</summary>
    [HttpPost("api/robots/{robotId:guid}/mobile-pairing-code")]
    [Authorize(Policy = AuthPolicies.LibraryManagement)]
    public async Task<IActionResult> CreatePairingCode(Guid robotId, CancellationToken cancellationToken)
    {
        var robot = await db.Robots.AsNoTracking()
            .Where(r => r.Id == robotId)
            .Select(r => new { r.Id, r.ProvisioningState })
            .FirstOrDefaultAsync(cancellationToken);
        if (robot is null) return NotFound(new { message = "Không tìm thấy robot." });
        if (string.Equals(robot.ProvisioningState, "DECOMMISSIONED", StringComparison.OrdinalIgnoreCase))
            return Conflict(new { message = "Robot đã ngừng sử dụng, không thể ghép nối Mobile." });

        var now = DateTime.UtcNow;
        var expiresAtUtc = now.AddMinutes(PairingCodeTtlMinutes);
        var rawCode = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        var codeHash = RobotCredentialHasher.HashSecret(rawCode);

        var pending = await db.MobileDevices
            .Where(d => d.RobotId == robotId && d.RevokedAtUtc == null && d.PairedAtUtc == null)
            .OrderByDescending(d => d.CreatedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);

        if (pending is null)
        {
            db.MobileDevices.Add(MobileDevice.CreatePendingPairing(robotId, codeHash, expiresAtUtc));
        }
        else
        {
            pending.RefreshPairingCode(codeHash, expiresAtUtc);
        }

        await db.SaveChangesAsync(cancellationToken);
        return Ok(new
        {
            pairingCode = rawCode,
            expiresAtUtc,
            robotId,
        });
    }

    /// <summary>Hủy ghép nối toàn bộ thiết bị Mobile hiện tại của robot.</summary>
    [HttpDelete("api/robots/{robotId:guid}/mobile-device")]
    [Authorize(Policy = AuthPolicies.LibraryManagement)]
    public async Task<IActionResult> RevokeMobileDevices(Guid robotId, CancellationToken cancellationToken)
    {
        var devices = await db.MobileDevices
            .Where(d => d.RobotId == robotId && d.RevokedAtUtc == null)
            .ToListAsync(cancellationToken);

        var now = DateTime.UtcNow;
        foreach (var device in devices)
            device.Revoke(now);

        if (devices.Count > 0)
            await db.SaveChangesAsync(cancellationToken);

        await hub.Clients.Group(RobotHub.RobotGroup(robotId)).SendAsync(
            "MobileDeviceStatusChanged",
            new
            {
                robotId,
                isPaired = false,
                deviceId = (Guid?)null,
                deviceName = (string?)null,
                pairedAtUtc = (DateTime?)null,
            },
            cancellationToken);

        return NoContent();
    }

    /// <summary>Mobile đổi mã 6 chữ số lấy thông tin chứng thực thiết bị lâu dài.</summary>
    [HttpPost("api/mobile/pair")]
    [AllowAnonymous]
    public async Task<IActionResult> Pair([FromBody] MobilePairRequest request, CancellationToken cancellationToken)
    {
        var code = (request.PairingCode ?? string.Empty).Trim();
        if (code.Length != 6 || !code.All(char.IsDigit))
            return BadRequest(new { message = "Mã ghép nối phải gồm đúng 6 chữ số." });

        var now = DateTime.UtcNow;
        var candidates = await db.MobileDevices
            .Where(d => d.RevokedAtUtc == null && d.PairedAtUtc == null && d.PairingCodeHash != null && d.PairingExpiresAtUtc > now)
            .OrderByDescending(d => d.CreatedAtUtc)
            .ToListAsync(cancellationToken);

        var matched = candidates.FirstOrDefault(c => RobotCredentialHasher.VerifySecret(code, c.PairingCodeHash!));
        if (matched is null)
            return Unauthorized(new { message = "Mã ghép nối không đúng hoặc đã hết hạn." });

        var previousDevices = await db.MobileDevices
            .Where(d => d.RobotId == matched.RobotId && d.Id != matched.Id && d.RevokedAtUtc == null)
            .ToListAsync(cancellationToken);
        foreach (var prev in previousDevices)
            prev.Revoke(now);

        var rawSecret = RobotCredentialHasher.GenerateSecret();
        var secretHash = RobotCredentialHasher.HashSecret(rawSecret);
        matched.CompletePairing(secretHash, request.DeviceName, now);
        await db.SaveChangesAsync(cancellationToken);

        await hub.Clients.Group(RobotHub.RobotGroup(matched.RobotId)).SendAsync(
            "MobileDeviceStatusChanged",
            new
            {
                robotId = matched.RobotId,
                isPaired = true,
                deviceId = matched.Id,
                deviceName = matched.DeviceName,
                pairedAtUtc = matched.PairedAtUtc,
            },
            cancellationToken);

        var robotName = await db.Robots.AsNoTracking()
            .Where(r => r.Id == matched.RobotId)
            .Select(r => r.Name)
            .FirstOrDefaultAsync(cancellationToken) ?? "LiBot";

        return Ok(new
        {
            deviceId = matched.Id,
            deviceSecret = rawSecret,
            robotId = matched.RobotId,
            robotName,
        });
    }

    /// <summary>Mobile dùng deviceId + deviceSecret để lấy JWT ngắn hạn (role=Reader, claim robot_id).</summary>
    [HttpPost("api/mobile/token")]
    [AllowAnonymous]
    public async Task<IActionResult> IssueToken([FromBody] MobileTokenRequest request, CancellationToken cancellationToken)
    {
        if (request.DeviceId == Guid.Empty || string.IsNullOrWhiteSpace(request.DeviceSecret))
            return BadRequest(new { message = "deviceId and deviceSecret are required." });

        var device = await db.MobileDevices.AsNoTracking()
            .FirstOrDefaultAsync(d => d.Id == request.DeviceId, cancellationToken);
        if (device is null || !device.IsPaired || !RobotCredentialHasher.VerifySecret(request.DeviceSecret, device.SecretHash!))
            return Unauthorized(new { message = "Thiết bị Mobile chưa được ghép nối hoặc đã bị thu hồi." });

        var jwt = jwtOptions.Value;
        var keyBytes = Encoding.UTF8.GetBytes(jwt.Key);
        var creds = new SigningCredentials(new SymmetricSecurityKey(keyBytes), SecurityAlgorithms.HmacSha256);
        var now = DateTime.UtcNow;
        var expiresAtUtc = now.AddMinutes(MobileTokenTtlMinutes);

        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, device.Id.ToString("D")),
            new Claim(ClaimTypes.Name, device.DeviceName ?? $"mobile-{device.RobotId:N}"),
            new Claim(ClaimTypes.Role, AuthRoles.Mobile),
            new Claim("robot_id", device.RobotId.ToString("D")),
        };

        var token = new JwtSecurityToken(
            issuer: jwt.Issuer,
            audience: jwt.Audience,
            claims: claims,
            notBefore: now,
            expires: expiresAtUtc,
            signingCredentials: creds);

        return Ok(new
        {
            accessToken = new JwtSecurityTokenHandler().WriteToken(token),
            expiresAtUtc,
            robotId = device.RobotId,
        });
    }

    /// <summary>Trả toàn bộ trạng thái Robot + Bản đồ đang hoạt động + Endpoints + Zones trong 1 request duy nhất cho Mobile.</summary>
    [HttpGet("api/mobile/context")]
    [Authorize(Policy = AuthPolicies.Mobile)]
    public async Task<IActionResult> GetContext(CancellationToken cancellationToken)
    {
        var (ok, robotId, errorResult) = await ValidateActiveMobileSessionAsync(cancellationToken);
        if (!ok) return errorResult!;

        var robot = await db.Robots.AsNoTracking()
            .Where(r => r.Id == robotId)
            .Select(r => new
            {
                r.Id,
                r.Name,
                r.ConnectionState,
                r.LocalizationState,
                r.ReportedActiveMapId,
                r.DesiredActiveMapId,
            })
            .FirstOrDefaultAsync(cancellationToken);
        if (robot is null) return NotFound(new { message = "Không tìm thấy robot." });

        var session = sessions.Get(robotId);
        var activeMapId = session?.ReportedActiveMapId ?? robot.ReportedActiveMapId ?? robot.DesiredActiveMapId;
        var connectionState = session?.ConnectionState ?? robot.ConnectionState;
        var localizationState = session?.LocalizationState ?? robot.LocalizationState;
        var battery = session?.BatteryPct ?? session?.LatestTelemetry?.Battery;

        string? mapName = null;
        Guid? floorId = null;
        string? floorName = null;
        object[] endpoints = [];
        object[] zones = [];

        if (activeMapId is Guid mapId && mapId != Guid.Empty)
        {
            var mapInfo = await (
                from m in db.Maps.AsNoTracking()
                join f in db.Floors.AsNoTracking() on m.FloorId equals f.Id
                where m.Id == mapId
                select new { m.Name, FloorId = f.Id, FloorName = f.Name })
                .FirstOrDefaultAsync(cancellationToken);
            if (mapInfo is not null)
            {
                mapName = mapInfo.Name;
                floorId = mapInfo.FloorId;
                floorName = mapInfo.FloorName;
            }

            endpoints = await db.Endpoints.AsNoTracking()
                .Where(ep => ep.MapId == mapId && ep.IsActive)
                .OrderBy(ep => ep.Name)
                .Select(ep => new
                {
                    ep.Id,
                    ep.MapId,
                    ep.Name,
                    ep.EndpointType,
                    ep.PositionX,
                    ep.PositionY,
                    ep.Theta,
                    ep.IsActive,
                })
                .ToArrayAsync(cancellationToken);

            zones = await db.Zones.AsNoTracking()
                .Where(z => z.MapId == mapId && z.IsActive)
                .OrderBy(z => z.Name)
                .Select(z => new
                {
                    z.Id,
                    z.MapId,
                    z.Name,
                    z.ZoneType,
                    z.MaxSpeed,
                    z.MinX,
                    z.MinY,
                    z.MaxX,
                    z.MaxY,
                    z.IsActive,
                })
                .ToArrayAsync(cancellationToken);
        }

        var workflowIds = await db.Workflows.AsNoTracking()
            .Where(w => w.Status == WorkflowStatus.Active && (w.Code == "SEARCH_AND_GUIDE_TO_BOOK" || w.Code == "SEARCH_AND_GUIDE_TO_FACILITY"))
            .Select(w => new { w.Id, w.Code })
            .ToListAsync(cancellationToken);

        return Ok(new
        {
            robotId = robot.Id,
            robotName = robot.Name,
            connectionState,
            localizationState,
            battery,
            activeMapId,
            mapName,
            floorId,
            floorName,
            bookGuidanceWorkflowId = workflowIds.FirstOrDefault(w => w.Code == "SEARCH_AND_GUIDE_TO_BOOK")?.Id,
            facilityGuidanceWorkflowId = workflowIds.FirstOrDefault(w => w.Code == "SEARCH_AND_GUIDE_TO_FACILITY")?.Id,
            endpoints,
            zones,
        });
    }

    /// <summary>Danh sách toàn bộ đầu sách thư viện kèm trạng thái sẵn sàng dẫn đường trên bản đồ hiện tại của Robot.</summary>
    [HttpGet("api/mobile/books")]
    [Authorize(Policy = AuthPolicies.Mobile)]
    public async Task<IActionResult> GetBooks(
        [FromQuery] string? search = null,
        [FromQuery] Guid? categoryId = null,
        [FromQuery] string? categoryName = null,
        [FromQuery] bool onlyGuideReady = false,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        var (ok, robotId, errorResult) = await ValidateActiveMobileSessionAsync(cancellationToken);
        if (!ok) return errorResult!;
        if (page < 1) return BadRequest(new { message = "page must be at least 1." });
        if (pageSize is < 1 or > 50) return BadRequest(new { message = "pageSize must be between 1 and 50." });

        var state = await ResolveRobotNavStateAsync(robotId, cancellationToken);
        var booksQuery =
            from book in db.Books.AsNoTracking()
            join cat in db.BookCategories.AsNoTracking() on book.CategoryId equals cat.Id into cats
            from cat in cats.DefaultIfEmpty()
            select new { Book = book, CategoryName = cat != null ? cat.Name : null };

        if (categoryId.HasValue && categoryId.Value != Guid.Empty)
            booksQuery = booksQuery.Where(x => x.Book.CategoryId == categoryId.Value);

        if (!string.IsNullOrWhiteSpace(categoryName) && !string.Equals(categoryName.Trim(), "All", StringComparison.OrdinalIgnoreCase))
        {
            var catTerm = categoryName.Trim();
            booksQuery = booksQuery.Where(x => x.CategoryName != null && x.CategoryName == catTerm);
        }

        if (onlyGuideReady)
        {
            if (state.ActiveMapId is not Guid readyMapId)
                return Ok(new { items = Array.Empty<object>(), page, pageSize, totalCount = 0, hasMore = false });

            booksQuery = booksQuery.Where(x =>
                (from copy in db.BookItems.AsNoTracking()
                 where copy.BookId == x.Book.Id && copy.Status == BookItemStatus.Available
                 join level in db.ShelfLevels.AsNoTracking() on copy.CurrentShelfLevelId equals level.Id
                 join shelf in db.Shelves.AsNoTracking() on level.ShelfId equals shelf.Id
                 join anchor in db.ShelfAnchors.AsNoTracking() on shelf.Id equals anchor.ShelfId
                 join ep in db.Endpoints.AsNoTracking() on anchor.StartEndpointId equals ep.Id
                 where ep.IsActive && ep.MapId == readyMapId
                 select copy.Id).Any());
        }

        var allCandidates = await booksQuery
            .OrderBy(x => x.Book.Title)
            .Select(x => new
            {
                x.Book.Id,
                x.Book.Isbn,
                x.Book.Title,
                x.Book.Author,
                x.CategoryName,
                x.Book.Image,
            })
            .ToListAsync(cancellationToken);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var normalizedSearch = NormalizeSearchText(search);
            allCandidates = allCandidates
                .Where(x =>
                    NormalizeSearchText(x.Title).Contains(normalizedSearch, StringComparison.Ordinal) ||
                    NormalizeSearchText(x.Author).Contains(normalizedSearch, StringComparison.Ordinal) ||
                    NormalizeSearchText(x.Isbn).Contains(normalizedSearch, StringComparison.Ordinal))
                .ToList();
        }

        var totalCount = allCandidates.Count;
        var paged = allCandidates
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToList();

        var bookIds = paged.Select(b => b.Id).ToList();
        var locations = bookIds.Count == 0
            ? []
            : await (
                from copy in db.BookItems.AsNoTracking()
                where bookIds.Contains(copy.BookId) && copy.Status == BookItemStatus.Available
                join level in db.ShelfLevels.AsNoTracking() on copy.CurrentShelfLevelId equals level.Id into levels
                from level in levels.DefaultIfEmpty()
                join shelf in db.Shelves.AsNoTracking() on level.ShelfId equals shelf.Id into shelves
                from shelf in shelves.DefaultIfEmpty()
                join aisle in db.Aisles.AsNoTracking() on shelf.AisleId equals aisle.Id into aisles
                from aisle in aisles.DefaultIfEmpty()
                join floor in db.Floors.AsNoTracking() on aisle.FloorId equals floor.Id into floors
                from floor in floors.DefaultIfEmpty()
                join anchor in db.ShelfAnchors.AsNoTracking() on shelf.Id equals anchor.ShelfId into anchors
                from anchor in anchors.DefaultIfEmpty()
                join ep in db.Endpoints.AsNoTracking().Where(e => e.IsActive)
                    on anchor.StartEndpointId equals ep.Id into endpoints
                from ep in endpoints.DefaultIfEmpty()
                select new
                {
                    copy.BookId,
                    FloorId = floor != null ? (Guid?)floor.Id : null,
                    FloorName = floor != null ? floor.Name : null,
                    ShelfName = shelf != null ? shelf.Name : null,
                    LevelNumber = level != null ? (int?)level.LevelNumber : null,
                    EndpointId = ep != null ? (Guid?)ep.Id : null,
                    EndpointMapId = ep != null ? (Guid?)ep.MapId : null,
                })
                .ToListAsync(cancellationToken);

        var byBook = locations.GroupBy(l => l.BookId).ToDictionary(g => g.Key, g => g.ToList());
        var items = paged.Select(b =>
        {
            byBook.TryGetValue(b.Id, out var locs);
            locs ??= [];
            var availableCopies = locs.Count;
            var onActiveMap = state.ActiveMapId.HasValue
                ? locs.FirstOrDefault(l => l.EndpointMapId == state.ActiveMapId.Value)
                : null;
            var onCurrentFloor = state.ActiveFloorId.HasValue
                ? locs.FirstOrDefault(l => l.FloorId == state.ActiveFloorId.Value)
                : null;
            var fallbackLoc = onActiveMap ?? onCurrentFloor ?? locs.FirstOrDefault();

            string guidanceStatus;
            if (availableCopies == 0)
                guidanceStatus = "OUT_OF_STOCK";
            else if (onActiveMap is not null)
                guidanceStatus = state.RobotReadyForNavigation ? "CAN_GUIDE" : "ROBOT_UNAVAILABLE";
            else if (onCurrentFloor is not null)
                guidanceStatus = "SHELF_NOT_MAPPED";
            else
                guidanceStatus = "DIFFERENT_FLOOR";

            return new
            {
                bookId = b.Id,
                isbn = b.Isbn,
                title = b.Title,
                author = b.Author,
                categoryName = b.CategoryName,
                image = b.Image,
                availableCopies,
                floorName = fallbackLoc?.FloorName,
                shelfName = fallbackLoc?.ShelfName,
                levelNumber = fallbackLoc?.LevelNumber,
                endpointId = onActiveMap?.EndpointId,
                guidanceStatus,
                canGuide = guidanceStatus == "CAN_GUIDE",
            };
        }).ToList();

        return Ok(new
        {
            items,
            page,
            pageSize,
            totalCount,
            hasMore = page * pageSize < totalCount,
        });
    }

    /// <summary>Danh sách địa điểm/khu vực trên thư viện (mặc định lọc theo tầng hiện tại của Robot).</summary>
    [HttpGet("api/mobile/facilities")]
    [Authorize(Policy = AuthPolicies.Mobile)]
    public async Task<IActionResult> GetFacilities(
        [FromQuery] string? search = null,
        [FromQuery] Guid? floorId = null,
        [FromQuery] bool onlyCurrentFloor = true,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        var (ok, robotId, errorResult) = await ValidateActiveMobileSessionAsync(cancellationToken);
        if (!ok) return errorResult!;
        if (page < 1) return BadRequest(new { message = "page must be at least 1." });
        if (pageSize is < 1 or > 50) return BadRequest(new { message = "pageSize must be between 1 and 50." });

        var state = await ResolveRobotNavStateAsync(robotId, cancellationToken);
        var query =
            from ep in db.Endpoints.AsNoTracking()
            join map in db.Maps.AsNoTracking() on ep.MapId equals map.Id
            join floor in db.Floors.AsNoTracking() on map.FloorId equals floor.Id
            where ep.IsActive && ep.EndpointType == "WAYPOINT" && map.Status == MapStatus.READY
            select new { Endpoint = ep, Map = map, Floor = floor };

        var targetFloorId = floorId ?? (onlyCurrentFloor ? state.ActiveFloorId : null);
        if (targetFloorId.HasValue && targetFloorId.Value != Guid.Empty)
            query = query.Where(x => x.Floor.Id == targetFloorId.Value);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(x => EF.Functions.Like(x.Endpoint.Name, $"%{term}%"));
        }

        var totalCount = await query.CountAsync(cancellationToken);
        var rawItems = await query
            .OrderBy(x => x.Floor.FloorNumber)
            .ThenBy(x => x.Endpoint.Name)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(x => new
            {
                x.Endpoint.Id,
                x.Endpoint.Name,
                FloorId = x.Floor.Id,
                FloorName = x.Floor.Name,
                MapId = x.Map.Id,
            })
            .ToListAsync(cancellationToken);

        var items = rawItems.Select(x =>
        {
            var isCurrentMap = state.ActiveMapId.HasValue && x.MapId == state.ActiveMapId.Value;
            var guidanceStatus = !isCurrentMap
                ? "DIFFERENT_FLOOR"
                : state.RobotReadyForNavigation
                    ? "CAN_GUIDE"
                    : "ROBOT_UNAVAILABLE";
            return new
            {
                facilityId = x.Id,
                name = x.Name,
                type = "ENDPOINT",
                floorId = x.FloorId,
                floorName = x.FloorName,
                mapId = x.MapId,
                endpointId = x.Id,
                isCurrentFloor = state.ActiveFloorId.HasValue && x.FloorId == state.ActiveFloorId.Value,
                guidanceStatus,
                canGuide = guidanceStatus == "CAN_GUIDE",
            };
        }).ToList();

        return Ok(new
        {
            items,
            page,
            pageSize,
            totalCount,
            hasMore = page * pageSize < totalCount,
        });
    }

    private async Task<(bool Ok, Guid RobotId, IActionResult? ErrorResult)> ValidateActiveMobileSessionAsync(
        CancellationToken cancellationToken)
    {
        if (!TryGetMobileRobotId(out var robotId))
            return (false, Guid.Empty, Forbid());

        if (User.IsInRole(AuthRoles.Mobile))
        {
            var deviceIdClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (!Guid.TryParse(deviceIdClaim, out var deviceId))
                return (false, Guid.Empty, Unauthorized(new { message = "Phiên thiết bị Mobile không hợp lệ." }));

            var active = await db.MobileDevices.AsNoTracking()
                .AnyAsync(
                    d => d.Id == deviceId && d.RobotId == robotId && d.RevokedAtUtc == null && d.PairedAtUtc != null,
                    cancellationToken);
            if (!active)
                return (false, Guid.Empty, Unauthorized(new { message = "Thiết bị Mobile đã bị ngắt kết nối hoặc thu hồi quyền." }));
        }

        return (true, robotId, null);
    }

    private static string NormalizeSearchText(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;
        var formD = input.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(formD.Length);
        foreach (var ch in formD)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
                continue;
            sb.Append(ch == 'đ' ? 'd' : ch);
        }
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    private bool TryGetMobileRobotId(out Guid robotId)
    {
        var claim = User.FindFirst("robot_id")?.Value;
        return Guid.TryParse(claim, out robotId) && robotId != Guid.Empty;
    }

    private async Task<(Guid? ActiveMapId, Guid? ActiveFloorId, bool RobotReadyForNavigation)> ResolveRobotNavStateAsync(
        Guid robotId,
        CancellationToken cancellationToken)
    {
        var robot = await db.Robots.AsNoTracking()
            .Where(r => r.Id == robotId)
            .Select(r => new
            {
                r.ConnectionState,
                r.LocalizationState,
                r.ReportedActiveMapId,
                r.DesiredActiveMapId,
            })
            .FirstOrDefaultAsync(cancellationToken);

        var session = sessions.Get(robotId);
        var activeMapId = session?.ReportedActiveMapId ?? robot?.ReportedActiveMapId ?? robot?.DesiredActiveMapId;
        var connectionState = session?.ConnectionState ?? robot?.ConnectionState;
        var localizationState = session?.LocalizationState ?? robot?.LocalizationState;
        var ready = string.Equals(connectionState, "ONLINE", StringComparison.OrdinalIgnoreCase)
            && string.Equals(localizationState, "LOCALIZED", StringComparison.OrdinalIgnoreCase);

        Guid? floorId = null;
        if (activeMapId is Guid mapId && mapId != Guid.Empty)
        {
            floorId = await db.Maps.AsNoTracking()
                .Where(m => m.Id == mapId)
                .Select(m => (Guid?)m.FloorId)
                .FirstOrDefaultAsync(cancellationToken);
        }

        return (activeMapId, floorId, ready);
    }
}
