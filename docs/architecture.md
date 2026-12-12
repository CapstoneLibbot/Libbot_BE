# Kiến trúc backend LiBot

Tài liệu này mô tả ranh giới kiến trúc hiện tại và hướng tổ chức mục tiêu cho backend .NET. Refactor đầu tiên được áp dụng theo lát cắt dọc `BookLending`; các module khác được chuyển dần theo cùng quy tắc để giữ nguyên API và dữ liệu đang sử dụng.

## Kiến trúc mục tiêu

```mermaid
flowchart LR
    Client[Web / Mobile / Robot] --> API[LiBot.Api<br/>HTTP, SignalR, MCP]
    API --> APP[LiBot.Application<br/>Use cases và ports]
    APP --> DOMAIN[LiBot.Domain<br/>Quy tắc nghiệp vụ]
    INFRA[LiBot.Infrastructure<br/>EF Core, MQTT, S3, workers] --> APP
    INFRA --> DOMAIN
    API -. composition root .-> INFRA
    API --> CONTRACTS[LiBot.Contracts<br/>Giao thức robot/workflow]
    INFRA --> CONTRACTS
```

- `Domain` độc lập với các project còn lại, chứa entity, aggregate, enum và quy tắc nghiệp vụ.
- `Application` chứa use case, kết quả ứng dụng và interface cho lưu trữ, robot, đồng hồ, thông báo. Tầng này không tham chiếu ASP.NET Core, EF Core hoặc Infrastructure.
- `Infrastructure` hiện thực các interface của Application bằng EF Core, SQL Server, MQTT cho robot, S3 và các adapter bên ngoài.
- `Api` nhận request, kiểm tra/mapping HTTP, gọi Application và chuyển kết quả thành HTTP. Đây cũng là composition root, nơi lắp ráp ứng dụng.
- `Contracts` chỉ dành cho payload/giao thức được chia sẻ ở ranh giới tiến trình, ví dụ robot runtime; không dùng làm nơi chứa quy tắc nghiệp vụ.

Quy tắc phụ thuộc:

```text
Domain         -> không phụ thuộc project nào
Application    -> Domain
Infrastructure -> Application, Domain, Contracts
Api            -> Application, Contracts, Infrastructure (chỉ để composition root)
```

## Cấu trúc thư mục mục tiêu

Tổ chức theo feature bên trong Application và theo adapter bên trong Infrastructure. Có thể chuyển từng module mà không đổi namespace/API công khai ngay lập tức.

```text
src/
├── LiBot.Domain/
│   ├── Common/
│   ├── Library/
│   ├── Inventory/
│   ├── Job/
│   ├── Robot/
│   └── Workflow/
├── LiBot.Application/
│   ├── Abstractions/
│   │   ├── Persistence/
│   │   ├── Robot/
│   │   └── Time/
│   ├── BookLending/
│   │   ├── Models/
│   │   ├── Ports/
│   │   └── UseCases/
│   ├── Guidance/
│   ├── Inventory/
│   ├── Jobs/
│   ├── Library/
│   └── Workflows/
├── LiBot.Infrastructure/
│   ├── Persistence/
│   │   ├── Configurations/
│   │   └── Migrations/
│   ├── Repositories/
│   ├── Robot/
│   ├── Realtime/
│   ├── Storage/
│   └── BackgroundJobs/
├── LiBot.Api/
│   ├── Controllers/
│   ├── Hubs/
│   ├── Middleware/
│   ├── Hosting/
│   └── Composition/
└── LiBot.Contracts/
    ├── Robot/
    └── Workflow/
```

Các feature cũ vẫn còn dùng chung `Interfaces/`, `Models/` và `Services/`; lát cắt `BookLending` đã chuyển sang cấu trúc feature riêng để làm mẫu. Có thể chuyển tiếp từng module mà không đổi HTTP contract.

## Refactor đã áp dụng: Book lending

Luồng `api/book-loans` trước đây để controller phụ thuộc trực tiếp `LiBotDbContext`, tự mở transaction, thực thi quy tắc mượn/trả và dựng response. Luồng sau refactor là:

```text
HTTP request
  -> BookLendingController
  -> IBookLendingService / BookLendingService
  -> IBookLendingRepository
  -> BookLendingRepository / LiBotDbContext
  -> SQL Server
```

- `BookLendingController` chỉ còn routing, HTTP status và body mapping.
- `BookLendingService` thực thi use case, kiểm tra trạng thái sách, tính partial return/cancel và tạo response models. Mượn, trả và hủy đọc dữ liệu kiểm tra cùng ghi thay đổi trong một transaction `Serializable` để tránh hai request đồng thời nhận cùng sách hoặc tạo biên nhận trả trùng.
- `IBookLendingRepository` định nghĩa các thao tác persistence cần thiết mà không để EF Core lọt vào Application.
- `BookLendingRepository` giữ toàn bộ truy vấn EF Core và ranh giới transaction.
- `TimeProvider` được inject để ngày ghi nhận mượn/trả có nguồn thời gian thay thế được.

Các đường dẫn, HTTP verbs, response DTO, thông báo lỗi, thứ tự danh sách, quy tắc chọn item, trạng thái mượn/trả và thao tác transaction được giữ nguyên. Không thay đổi schema hay migration.

## Đánh giá hiện trạng và việc cần làm tiếp

Nền tảng đã tách thành bốn project chính, nhưng các ranh giới chưa đồng đều:

1. `LowBatteryChargingCoordinator` ở API vừa là hosted worker, vừa điều phối nghiệp vụ, đọc `LiBotDbContext`, gửi lệnh robot và phát SignalR. Chuyển tiếp theo thành Application use case + repository/runtime/notification ports; giữ hosted service làm adapter nhận sự kiện và gọi use case.
2. Các controller lớn như `WorkflowDataController`, `JobController` và `PatrolActionsController` còn giữ nhiều điều phối và chuyển đổi dữ liệu. Tách theo nhóm use case trước, giữ controller thành adapter HTTP mỏng.
3. `BookGuidanceService`, `FacilityGuidanceService` và `InventoryWorkflowService` nằm trong Infrastructure nhưng có logic điều phối nghiệp vụ. Chuyển logic quy tắc sang Application; Infrastructure giữ lưu trữ, giao vận robot và runtime registry.
4. Đăng ký các Application service đã được chuyển về `LiBot.Api.Composition`; Infrastructure vẫn đăng ký một số service điều phối workflow nằm trong chính Infrastructure. Tiếp tục chuyển đăng ký theo module khi dời use case ra khỏi Infrastructure.
5. Các simulation store tĩnh là dữ liệu trong bộ nhớ của một process. Giữ nguyên cho chế độ mô phỏng hiện tại; khi cần chạy nhiều instance, thay bằng store có phạm vi dùng chung và TTL phù hợp.

Thứ tự chuyển đổi đề xuất: hoàn tất các controller còn truy cập DbContext trực tiếp; tách hosted worker và orchestration; chuyển dần các workflow service theo feature; rồi mới gom DI/configuration. Mỗi bước cần giữ nguyên route, payload, mã lỗi, trạng thái job và side effects để hạn chế rủi ro khi triển khai.
