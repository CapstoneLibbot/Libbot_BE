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
using LiBot.Domain.Robot;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace LiBot.Api.Controllers;

/// <summary>Ghép nối thiết bị Mobile gắn trên Robot và cung cấp API chuẩn hóa cho ứng dụng Mobile.</summary>
[ApiController]
[WrapBaseResponse]
public sealed class MobileController(
    IMobileRepository mobileRepository,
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
        if (!await mobileRepository.RobotExistsAsync(robotId, cancellationToken))
            return NotFound(new { message = "Không tìm thấy robot." });

        var paired = await mobileRepository.GetLatestPairedDeviceAsync(robotId, cancellationToken);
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
        var robot = await mobileRepository.GetRobotBriefAsync(robotId, cancellationToken);
        if (robot is null) return NotFound(new { message = "Không tìm thấy robot." });
        if (string.Equals(robot.ProvisioningState, "DECOMMISSIONED", StringComparison.OrdinalIgnoreCase))
            return Conflict(new { message = "Robot đã ngừng sử dụng, không thể ghép nối Mobile." });

        var now = DateTime.UtcNow;
        var expiresAtUtc = now.AddMinutes(PairingCodeTtlMinutes);
        var rawCode = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        var codeHash = RobotCredentialHasher.HashSecret(rawCode);

        var pending = await mobileRepository.GetLatestPendingPairingAsync(robotId, cancellationToken);
        if (pending is null)
            await mobileRepository.AddMobileDeviceAsync(MobileDevice.CreatePendingPairing(robotId, codeHash, expiresAtUtc), cancellationToken);
        else
            pending.RefreshPairingCode(codeHash, expiresAtUtc);

        await mobileRepository.SaveChangesAsync(cancellationToken);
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
        var devices = await mobileRepository.GetActiveMobileDevicesForRobotAsync(robotId, cancellationToken);
        var now = DateTime.UtcNow;
        foreach (var device in devices)
            device.Revoke(now);

        if (devices.Count > 0)
            await mobileRepository.SaveChangesAsync(cancellationToken);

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
        var candidates = await mobileRepository.GetValidPendingPairingsAsync(now, cancellationToken);
        var matched = candidates.FirstOrDefault(c => RobotCredentialHasher.VerifySecret(code, c.PairingCodeHash!));
        if (matched is null)
            return Unauthorized(new { message = "Mã ghép nối không đúng hoặc đã hết hạn." });

        var previousDevices = await mobileRepository.GetOtherActiveDevicesAsync(matched.RobotId, matched.Id, cancellationToken);
        foreach (var prev in previousDevices)
            prev.Revoke(now);

        var rawSecret = RobotCredentialHasher.GenerateSecret();
        var secretHash = RobotCredentialHasher.HashSecret(rawSecret);
        matched.CompletePairing(secretHash, request.DeviceName, now);
        await mobileRepository.SaveChangesAsync(cancellationToken);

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

        var robotName = await mobileRepository.GetRobotNameAsync(matched.RobotId, cancellationToken) ?? "LiBot";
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

        var device = await mobileRepository.GetMobileDeviceByIdAsync(request.DeviceId, cancellationToken);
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

        var robot = await mobileRepository.GetRobotBriefAsync(robotId, cancellationToken);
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
            var mapInfo = await mobileRepository.GetMapFloorInfoAsync(mapId, cancellationToken);
            if (mapInfo is not null)
            {
                mapName = mapInfo.Name;
                floorId = mapInfo.FloorId;
                floorName = mapInfo.FloorName;
            }

            endpoints = (await mobileRepository.GetActiveEndpointsOnMapAsync(mapId, cancellationToken))
                .Select(ep => (object)new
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
                .ToArray();

            zones = (await mobileRepository.GetActiveZonesOnMapAsync(mapId, cancellationToken))
                .Select(z => (object)new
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
                .ToArray();
        }

        var workflowIds = await mobileRepository.GetGuidanceWorkflowIdsAsync(cancellationToken);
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
            bookGuidanceWorkflowId = workflowIds.BookGuidanceWorkflowId,
            facilityGuidanceWorkflowId = workflowIds.FacilityGuidanceWorkflowId,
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
        if (onlyGuideReady && state.ActiveMapId is null)
            return Ok(new { items = Array.Empty<object>(), page, pageSize, totalCount = 0, hasMore = false });

        var allCandidates = await mobileRepository.GetBookCandidatesAsync(
            categoryId,
            categoryName,
            onlyGuideReady ? state.ActiveMapId : null,
            cancellationToken);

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

        var locations = await mobileRepository.GetAvailableBookLocationsAsync(
            paged.Select(b => b.Id).ToList(),
            cancellationToken);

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
        var targetFloorId = floorId ?? (onlyCurrentFloor ? state.ActiveFloorId : null);
        var (rawItems, totalCount) = await mobileRepository.SearchFacilitiesAsync(
            targetFloorId, search, page, pageSize, cancellationToken);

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
                facilityId = x.EndpointId,
                name = x.Name,
                type = "ENDPOINT",
                floorId = x.FloorId,
                floorName = x.FloorName,
                mapId = x.MapId,
                endpointId = x.EndpointId,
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

            var active = await mobileRepository.IsMobileDeviceActiveAsync(deviceId, robotId, cancellationToken);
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
        var robot = await mobileRepository.GetRobotBriefAsync(robotId, cancellationToken);
        var session = sessions.Get(robotId);
        var activeMapId = session?.ReportedActiveMapId ?? robot?.ReportedActiveMapId ?? robot?.DesiredActiveMapId;
        var connectionState = session?.ConnectionState ?? robot?.ConnectionState;
        var localizationState = session?.LocalizationState ?? robot?.LocalizationState;
        var ready = string.Equals(connectionState, "ONLINE", StringComparison.OrdinalIgnoreCase)
            && string.Equals(localizationState, "LOCALIZED", StringComparison.OrdinalIgnoreCase);

        Guid? floorId = null;
        if (activeMapId is Guid mapId && mapId != Guid.Empty)
            floorId = await mobileRepository.GetMapFloorIdAsync(mapId, cancellationToken);

        return (activeMapId, floorId, ready);
    }
}
