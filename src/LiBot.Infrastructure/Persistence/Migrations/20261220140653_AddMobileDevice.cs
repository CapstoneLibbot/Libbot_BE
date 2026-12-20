using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LiBot.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddMobileDevice : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ACCOUNT",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    username = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    password_hash = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    role = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    email = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    full_name = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    phone = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    status = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    created_at = table.Column<DateTime>(type: "datetime2", nullable: false),
                    updated_at = table.Column<DateTime>(type: "datetime2", nullable: false),
                    last_login_at = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ACCOUNT", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "BOOK_CATEGORY",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    name = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    description = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BOOK_CATEGORY", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "BOOK_ISSUE",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    issue_type = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    issue_date = table.Column<DateOnly>(type: "date", nullable: true),
                    status = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    total = table.Column<int>(type: "int", nullable: false),
                    note = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    related_issue_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BOOK_ISSUE", x => x.id);
                    table.ForeignKey(
                        name: "FK_BOOK_ISSUE_BOOK_ISSUE_related_issue_id",
                        column: x => x.related_issue_id,
                        principalTable: "BOOK_ISSUE",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "ENDPOINT_GROUP",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    name = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    description = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ENDPOINT_GROUP", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "FLOOR",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    name = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    floor_number = table.Column<int>(type: "int", nullable: false),
                    description = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FLOOR", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "ROBOT_MODEL",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    code = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    capabilities = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    default_params = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    is_active = table.Column<bool>(type: "bit", nullable: false, defaultValue: true),
                    created_at = table.Column<DateTime>(type: "datetime2", nullable: false),
                    updated_at = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ROBOT_MODEL", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "WORKFLOW",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    name = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    description = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    type = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    code = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    create_at = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WORKFLOW", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "AUDIT_LOG",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    account_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    action = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    entity_type = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    entity_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    old_value = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    new_value = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    created_at = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AUDIT_LOG", x => x.id);
                    table.ForeignKey(
                        name: "FK_AUDIT_LOG_ACCOUNT_account_id",
                        column: x => x.account_id,
                        principalTable: "ACCOUNT",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "AUTH_SESSION",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    account_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    token_hash = table.Column<string>(type: "char(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: false),
                    created_at = table.Column<DateTime>(type: "datetime2", nullable: false),
                    expires_at = table.Column<DateTime>(type: "datetime2", nullable: false),
                    revoked_at = table.Column<DateTime>(type: "datetime2", nullable: true),
                    replaced_by_session_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AUTH_SESSION", x => x.id);
                    table.ForeignKey(
                        name: "FK_AUTH_SESSION_ACCOUNT_account_id",
                        column: x => x.account_id,
                        principalTable: "ACCOUNT",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "NOTIFICATION",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    account_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    type = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    title = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    message = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    severity = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    is_read = table.Column<bool>(type: "bit", nullable: false),
                    read_at_utc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    created_at = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NOTIFICATION", x => x.id);
                    table.ForeignKey(
                        name: "FK_NOTIFICATION_ACCOUNT_account_id",
                        column: x => x.account_id,
                        principalTable: "ACCOUNT",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "BOOK",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    category_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    isbn = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    title = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    author = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    publisher = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    publication_year = table.Column<int>(type: "int", nullable: true),
                    image_url = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    description = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BOOK", x => x.id);
                    table.ForeignKey(
                        name: "FK_BOOK_BOOK_CATEGORY_category_id",
                        column: x => x.category_id,
                        principalTable: "BOOK_CATEGORY",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "AISLE",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    floor_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    name = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    description = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AISLE", x => x.id);
                    table.ForeignKey(
                        name: "FK_AISLE_FLOOR_floor_id",
                        column: x => x.floor_id,
                        principalTable: "FLOOR",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "SCHEDULE",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    workflow_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    is_active = table.Column<bool>(type: "bit", nullable: false),
                    name = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    data = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    schedule_type = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    schedule_time = table.Column<TimeOnly>(type: "time", nullable: false),
                    start_date = table.Column<DateOnly>(type: "date", nullable: false),
                    end_date = table.Column<DateOnly>(type: "date", nullable: true),
                    last_run_at = table.Column<DateTime>(type: "datetime2", nullable: true),
                    next_run_at = table.Column<DateTime>(type: "datetime2", nullable: true),
                    created_at = table.Column<DateTime>(type: "datetime2", nullable: false),
                    updated_at = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SCHEDULE", x => x.id);
                    table.ForeignKey(
                        name: "FK_SCHEDULE_WORKFLOW_workflow_id",
                        column: x => x.workflow_id,
                        principalTable: "WORKFLOW",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "WORKFLOW_STEP",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    workflow_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    name = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    sequence_no = table.Column<int>(type: "int", nullable: false),
                    step_type = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    configuration = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    description = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    created_at = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WORKFLOW_STEP", x => x.id);
                    table.ForeignKey(
                        name: "FK_WORKFLOW_STEP_WORKFLOW_workflow_id",
                        column: x => x.workflow_id,
                        principalTable: "WORKFLOW",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "SHELF",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    aisle_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    name = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    description = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SHELF", x => x.id);
                    table.ForeignKey(
                        name: "FK_SHELF_AISLE_aisle_id",
                        column: x => x.aisle_id,
                        principalTable: "AISLE",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "SHELF_LEVEL",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    shelf_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    name = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    level_number = table.Column<int>(type: "int", nullable: false),
                    status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SHELF_LEVEL", x => x.id);
                    table.ForeignKey(
                        name: "FK_SHELF_LEVEL_SHELF_shelf_id",
                        column: x => x.shelf_id,
                        principalTable: "SHELF",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "BOOK_ITEM",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    book_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    barcode = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    expected_shelf_level_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    current_shelf_level_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    last_inventory_at = table.Column<DateTime>(type: "datetime2", nullable: true),
                    status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BOOK_ITEM", x => x.id);
                    table.ForeignKey(
                        name: "FK_BOOK_ITEM_BOOK_book_id",
                        column: x => x.book_id,
                        principalTable: "BOOK",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_BOOK_ITEM_SHELF_LEVEL_current_shelf_level_id",
                        column: x => x.current_shelf_level_id,
                        principalTable: "SHELF_LEVEL",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_BOOK_ITEM_SHELF_LEVEL_expected_shelf_level_id",
                        column: x => x.expected_shelf_level_id,
                        principalTable: "SHELF_LEVEL",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "BOOK_ISSUE_DETAIL",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    issue_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    book_item_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    note = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BOOK_ISSUE_DETAIL", x => x.id);
                    table.ForeignKey(
                        name: "FK_BOOK_ISSUE_DETAIL_BOOK_ISSUE_issue_id",
                        column: x => x.issue_id,
                        principalTable: "BOOK_ISSUE",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_BOOK_ISSUE_DETAIL_BOOK_ITEM_book_item_id",
                        column: x => x.book_item_id,
                        principalTable: "BOOK_ITEM",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "ENDPOINT",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    map_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    name = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    endpoint_type = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    description = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    position_x = table.Column<double>(type: "float", nullable: false),
                    position_y = table.Column<double>(type: "float", nullable: false),
                    theta = table.Column<double>(type: "float", nullable: false),
                    is_active = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ENDPOINT", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "ENDPOINT_GROUP_MEMBER",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    enpoint_group_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    endpoint_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ENDPOINT_GROUP_MEMBER", x => x.id);
                    table.ForeignKey(
                        name: "FK_ENDPOINT_GROUP_MEMBER_ENDPOINT_GROUP_enpoint_group_id",
                        column: x => x.enpoint_group_id,
                        principalTable: "ENDPOINT_GROUP",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_ENDPOINT_GROUP_MEMBER_ENDPOINT_endpoint_id",
                        column: x => x.endpoint_id,
                        principalTable: "ENDPOINT",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "FEEDBACK",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    job_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    rating = table.Column<int>(type: "int", nullable: false),
                    comment = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FEEDBACK", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "INVENTORY_REPORT",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    job_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    scope_context = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    total_shelfs = table.Column<int>(type: "int", nullable: false),
                    total_book_scaned = table.Column<int>(type: "int", nullable: false),
                    total_available = table.Column<int>(type: "int", nullable: false),
                    total_misplaced = table.Column<int>(type: "int", nullable: false),
                    total_missing = table.Column<int>(type: "int", nullable: false),
                    total_tilted = table.Column<int>(type: "int", nullable: false),
                    status = table.Column<int>(type: "int", nullable: false),
                    data = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    created_at = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_INVENTORY_REPORT", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "INVENTORY_REPORT_DETAIL",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    report_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    book_item_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    qr_code = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    expected_shelf_level_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    detected_shelf_level_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    status = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    result = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_INVENTORY_REPORT_DETAIL", x => x.id);
                    table.ForeignKey(
                        name: "FK_INVENTORY_REPORT_DETAIL_BOOK_ITEM_book_item_id",
                        column: x => x.book_item_id,
                        principalTable: "BOOK_ITEM",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_INVENTORY_REPORT_DETAIL_INVENTORY_REPORT_report_id",
                        column: x => x.report_id,
                        principalTable: "INVENTORY_REPORT",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_INVENTORY_REPORT_DETAIL_SHELF_LEVEL_detected_shelf_level_id",
                        column: x => x.detected_shelf_level_id,
                        principalTable: "SHELF_LEVEL",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_INVENTORY_REPORT_DETAIL_SHELF_LEVEL_expected_shelf_level_id",
                        column: x => x.expected_shelf_level_id,
                        principalTable: "SHELF_LEVEL",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "JOB",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    name = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    description = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    status = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    robot_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    workflow_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    map_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    priority = table.Column<int>(type: "int", nullable: false),
                    scope_context = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    create_at = table.Column<DateTime>(type: "datetime2", nullable: false),
                    started_at = table.Column<DateTime>(type: "datetime2", nullable: true),
                    completed_at = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JOB", x => x.id);
                    table.ForeignKey(
                        name: "FK_JOB_WORKFLOW_workflow_id",
                        column: x => x.workflow_id,
                        principalTable: "WORKFLOW",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "JOB_STEP",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    job_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    workflow_step_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    sequence = table.Column<int>(type: "int", nullable: false),
                    step_type = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    status = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    configuration = table.Column<string>(type: "nvarchar(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JOB_STEP", x => x.id);
                    table.ForeignKey(
                        name: "FK_JOB_STEP_JOB_job_id",
                        column: x => x.job_id,
                        principalTable: "JOB",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_JOB_STEP_WORKFLOW_STEP_workflow_step_id",
                        column: x => x.workflow_step_id,
                        principalTable: "WORKFLOW_STEP",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "PATROL_REPORT",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    job_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    status = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    data = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    created_at = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PATROL_REPORT", x => x.id);
                    table.ForeignKey(
                        name: "FK_PATROL_REPORT_JOB_job_id",
                        column: x => x.job_id,
                        principalTable: "JOB",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "JOB_EVENT",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    job_step_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    event_time = table.Column<DateTime>(type: "datetime2", nullable: false),
                    data = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JOB_EVENT", x => x.id);
                    table.ForeignKey(
                        name: "FK_JOB_EVENT_JOB_STEP_job_step_id",
                        column: x => x.job_step_id,
                        principalTable: "JOB_STEP",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "MAP",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    floor_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    source_robot_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    name = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    width = table.Column<int>(type: "int", nullable: true),
                    height = table.Column<int>(type: "int", nullable: true),
                    resolution = table.Column<double>(type: "float", nullable: true),
                    origin_x = table.Column<double>(type: "float", nullable: true),
                    origin_y = table.Column<double>(type: "float", nullable: true),
                    origin_yaw = table.Column<double>(type: "float", nullable: true),
                    storage_path_pgm = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    storage_path_yaml = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    storage_path_preview = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    checksum_sha256 = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    zones_checksum = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    created_at = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MAP", x => x.id);
                    table.ForeignKey(
                        name: "FK_MAP_FLOOR_floor_id",
                        column: x => x.floor_id,
                        principalTable: "FLOOR",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "ROBOT",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    model_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    name = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    serial_number = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    provisioning_state = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    param_overrides = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    desired_active_map_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    reported_active_map_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    localization_state = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    connection_state = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    last_seen_at = table.Column<DateTime>(type: "datetime2", nullable: true),
                    create_at = table.Column<DateTime>(type: "datetime2", nullable: false),
                    update_at = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ROBOT", x => x.id);
                    table.ForeignKey(
                        name: "FK_ROBOT_MAP_desired_active_map_id",
                        column: x => x.desired_active_map_id,
                        principalTable: "MAP",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_ROBOT_MAP_reported_active_map_id",
                        column: x => x.reported_active_map_id,
                        principalTable: "MAP",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_ROBOT_ROBOT_MODEL_model_id",
                        column: x => x.model_id,
                        principalTable: "ROBOT_MODEL",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "SHELF_ANCHOR",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    shelf_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    map_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    start_endpoint_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    end_endpoint_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SHELF_ANCHOR", x => x.id);
                    table.ForeignKey(
                        name: "FK_SHELF_ANCHOR_ENDPOINT_end_endpoint_id",
                        column: x => x.end_endpoint_id,
                        principalTable: "ENDPOINT",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_SHELF_ANCHOR_ENDPOINT_start_endpoint_id",
                        column: x => x.start_endpoint_id,
                        principalTable: "ENDPOINT",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_SHELF_ANCHOR_MAP_map_id",
                        column: x => x.map_id,
                        principalTable: "MAP",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_SHELF_ANCHOR_SHELF_shelf_id",
                        column: x => x.shelf_id,
                        principalTable: "SHELF",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "ZONE",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    map_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    name = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    description = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    zone_type = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    max_speed = table.Column<double>(type: "float", nullable: false),
                    min_x = table.Column<double>(type: "float", nullable: false),
                    min_y = table.Column<double>(type: "float", nullable: false),
                    max_x = table.Column<double>(type: "float", nullable: false),
                    max_y = table.Column<double>(type: "float", nullable: false),
                    is_active = table.Column<bool>(type: "bit", nullable: false),
                    created_at = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ZONE", x => x.id);
                    table.ForeignKey(
                        name: "FK_ZONE_MAP_map_id",
                        column: x => x.map_id,
                        principalTable: "MAP",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "MOBILE_DEVICE",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    robot_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    device_name = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: true),
                    secret_hash = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: true),
                    pairing_code_hash = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: true),
                    pairing_expires_at_utc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    paired_at_utc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    revoked_at_utc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MOBILE_DEVICE", x => x.id);
                    table.ForeignKey(
                        name: "FK_MOBILE_DEVICE_ROBOT_robot_id",
                        column: x => x.robot_id,
                        principalTable: "ROBOT",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ROBOT_CREDENTIAL",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    robot_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    type = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    secret_hash = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false),
                    revoked_at = table.Column<DateTime>(type: "datetime2", nullable: true),
                    created_at = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ROBOT_CREDENTIAL", x => x.id);
                    table.ForeignKey(
                        name: "FK_ROBOT_CREDENTIAL_ROBOT_robot_id",
                        column: x => x.robot_id,
                        principalTable: "ROBOT",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ROBOT_LOG",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    robot_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    map_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    position_x = table.Column<double>(type: "float", nullable: false),
                    position_y = table.Column<double>(type: "float", nullable: false),
                    status = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    data = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    record_at = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ROBOT_LOG", x => x.id);
                    table.ForeignKey(
                        name: "FK_ROBOT_LOG_MAP_map_id",
                        column: x => x.map_id,
                        principalTable: "MAP",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_ROBOT_LOG_ROBOT_robot_id",
                        column: x => x.robot_id,
                        principalTable: "ROBOT",
                        principalColumn: "id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_AISLE_floor_id",
                table: "AISLE",
                column: "floor_id");

            migrationBuilder.CreateIndex(
                name: "IX_AUDIT_LOG_account_id",
                table: "AUDIT_LOG",
                column: "account_id");

            migrationBuilder.CreateIndex(
                name: "IX_AUTH_SESSION_ACCOUNT_ID",
                table: "AUTH_SESSION",
                column: "account_id");

            migrationBuilder.CreateIndex(
                name: "IX_AUTH_SESSION_EXPIRES_AT",
                table: "AUTH_SESSION",
                column: "expires_at");

            migrationBuilder.CreateIndex(
                name: "IX_AUTH_SESSION_token_hash",
                table: "AUTH_SESSION",
                column: "token_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BOOK_category_id",
                table: "BOOK",
                column: "category_id");

            migrationBuilder.CreateIndex(
                name: "IX_BOOK_ISSUE_related_issue_id",
                table: "BOOK_ISSUE",
                column: "related_issue_id");

            migrationBuilder.CreateIndex(
                name: "IX_BOOK_ISSUE_DETAIL_book_item_id",
                table: "BOOK_ISSUE_DETAIL",
                column: "book_item_id");

            migrationBuilder.CreateIndex(
                name: "IX_BOOK_ISSUE_DETAIL_issue_id",
                table: "BOOK_ISSUE_DETAIL",
                column: "issue_id");

            migrationBuilder.CreateIndex(
                name: "IX_BOOK_ITEM_book_id",
                table: "BOOK_ITEM",
                column: "book_id");

            migrationBuilder.CreateIndex(
                name: "IX_BOOK_ITEM_current_shelf_level_id",
                table: "BOOK_ITEM",
                column: "current_shelf_level_id");

            migrationBuilder.CreateIndex(
                name: "IX_BOOK_ITEM_expected_shelf_level_id",
                table: "BOOK_ITEM",
                column: "expected_shelf_level_id");

            migrationBuilder.CreateIndex(
                name: "IX_ENDPOINT_map_id",
                table: "ENDPOINT",
                column: "map_id");

            migrationBuilder.CreateIndex(
                name: "IX_ENDPOINT_GROUP_MEMBER_endpoint_id",
                table: "ENDPOINT_GROUP_MEMBER",
                column: "endpoint_id");

            migrationBuilder.CreateIndex(
                name: "IX_ENDPOINT_GROUP_MEMBER_enpoint_group_id",
                table: "ENDPOINT_GROUP_MEMBER",
                column: "enpoint_group_id");

            migrationBuilder.CreateIndex(
                name: "IX_FEEDBACK_job_id",
                table: "FEEDBACK",
                column: "job_id");

            migrationBuilder.CreateIndex(
                name: "IX_INVENTORY_REPORT_job_id",
                table: "INVENTORY_REPORT",
                column: "job_id");

            migrationBuilder.CreateIndex(
                name: "IX_INVENTORY_REPORT_DETAIL_book_item_id",
                table: "INVENTORY_REPORT_DETAIL",
                column: "book_item_id");

            migrationBuilder.CreateIndex(
                name: "IX_INVENTORY_REPORT_DETAIL_detected_shelf_level_id",
                table: "INVENTORY_REPORT_DETAIL",
                column: "detected_shelf_level_id");

            migrationBuilder.CreateIndex(
                name: "IX_INVENTORY_REPORT_DETAIL_expected_shelf_level_id",
                table: "INVENTORY_REPORT_DETAIL",
                column: "expected_shelf_level_id");

            migrationBuilder.CreateIndex(
                name: "IX_INVENTORY_REPORT_DETAIL_report_id",
                table: "INVENTORY_REPORT_DETAIL",
                column: "report_id");

            migrationBuilder.CreateIndex(
                name: "IX_JOB_map_id",
                table: "JOB",
                column: "map_id");

            migrationBuilder.CreateIndex(
                name: "IX_JOB_robot_id",
                table: "JOB",
                column: "robot_id");

            migrationBuilder.CreateIndex(
                name: "IX_JOB_workflow_id",
                table: "JOB",
                column: "workflow_id");

            migrationBuilder.CreateIndex(
                name: "IX_JOB_EVENT_job_step_id",
                table: "JOB_EVENT",
                column: "job_step_id");

            migrationBuilder.CreateIndex(
                name: "IX_JOB_STEP_job_id",
                table: "JOB_STEP",
                column: "job_id");

            migrationBuilder.CreateIndex(
                name: "IX_JOB_STEP_workflow_step_id",
                table: "JOB_STEP",
                column: "workflow_step_id");

            migrationBuilder.CreateIndex(
                name: "IX_MAP_floor_id",
                table: "MAP",
                column: "floor_id");

            migrationBuilder.CreateIndex(
                name: "IX_MAP_source_robot_id",
                table: "MAP",
                column: "source_robot_id");

            migrationBuilder.CreateIndex(
                name: "IX_MOBILE_DEVICE_robot_id",
                table: "MOBILE_DEVICE",
                column: "robot_id");

            migrationBuilder.CreateIndex(
                name: "IX_NOTIFICATION_account_id",
                table: "NOTIFICATION",
                column: "account_id");

            migrationBuilder.CreateIndex(
                name: "IX_PATROL_REPORT_job_id",
                table: "PATROL_REPORT",
                column: "job_id");

            migrationBuilder.CreateIndex(
                name: "IX_ROBOT_desired_active_map_id",
                table: "ROBOT",
                column: "desired_active_map_id");

            migrationBuilder.CreateIndex(
                name: "IX_ROBOT_model_id",
                table: "ROBOT",
                column: "model_id");

            migrationBuilder.CreateIndex(
                name: "IX_ROBOT_reported_active_map_id",
                table: "ROBOT",
                column: "reported_active_map_id");

            migrationBuilder.CreateIndex(
                name: "IX_ROBOT_serial_number",
                table: "ROBOT",
                column: "serial_number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ROBOT_CREDENTIAL_robot_id",
                table: "ROBOT_CREDENTIAL",
                column: "robot_id");

            migrationBuilder.CreateIndex(
                name: "IX_ROBOT_LOG_map_id",
                table: "ROBOT_LOG",
                column: "map_id");

            migrationBuilder.CreateIndex(
                name: "IX_ROBOT_LOG_robot_id",
                table: "ROBOT_LOG",
                column: "robot_id");

            migrationBuilder.CreateIndex(
                name: "IX_ROBOT_MODEL_code",
                table: "ROBOT_MODEL",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SCHEDULE_workflow_id",
                table: "SCHEDULE",
                column: "workflow_id");

            migrationBuilder.CreateIndex(
                name: "IX_SHELF_aisle_id",
                table: "SHELF",
                column: "aisle_id");

            migrationBuilder.CreateIndex(
                name: "IX_SHELF_ANCHOR_end_endpoint_id",
                table: "SHELF_ANCHOR",
                column: "end_endpoint_id");

            migrationBuilder.CreateIndex(
                name: "IX_SHELF_ANCHOR_map_id",
                table: "SHELF_ANCHOR",
                column: "map_id");

            migrationBuilder.CreateIndex(
                name: "IX_SHELF_ANCHOR_shelf_id_map_id",
                table: "SHELF_ANCHOR",
                columns: new[] { "shelf_id", "map_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SHELF_ANCHOR_start_endpoint_id",
                table: "SHELF_ANCHOR",
                column: "start_endpoint_id");

            migrationBuilder.CreateIndex(
                name: "IX_SHELF_LEVEL_shelf_id",
                table: "SHELF_LEVEL",
                column: "shelf_id");

            migrationBuilder.CreateIndex(
                name: "IX_WORKFLOW_code",
                table: "WORKFLOW",
                column: "code",
                unique: true,
                filter: "[code] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_WORKFLOW_STEP_workflow_id",
                table: "WORKFLOW_STEP",
                column: "workflow_id");

            migrationBuilder.CreateIndex(
                name: "IX_ZONE_map_id",
                table: "ZONE",
                column: "map_id");

            migrationBuilder.AddForeignKey(
                name: "FK_ENDPOINT_MAP_map_id",
                table: "ENDPOINT",
                column: "map_id",
                principalTable: "MAP",
                principalColumn: "id");

            migrationBuilder.AddForeignKey(
                name: "FK_FEEDBACK_JOB_job_id",
                table: "FEEDBACK",
                column: "job_id",
                principalTable: "JOB",
                principalColumn: "id");

            migrationBuilder.AddForeignKey(
                name: "FK_INVENTORY_REPORT_JOB_job_id",
                table: "INVENTORY_REPORT",
                column: "job_id",
                principalTable: "JOB",
                principalColumn: "id");

            migrationBuilder.AddForeignKey(
                name: "FK_JOB_MAP_map_id",
                table: "JOB",
                column: "map_id",
                principalTable: "MAP",
                principalColumn: "id");

            migrationBuilder.AddForeignKey(
                name: "FK_JOB_ROBOT_robot_id",
                table: "JOB",
                column: "robot_id",
                principalTable: "ROBOT",
                principalColumn: "id");

            migrationBuilder.AddForeignKey(
                name: "FK_MAP_ROBOT_source_robot_id",
                table: "MAP",
                column: "source_robot_id",
                principalTable: "ROBOT",
                principalColumn: "id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_MAP_FLOOR_floor_id",
                table: "MAP");

            migrationBuilder.DropForeignKey(
                name: "FK_ROBOT_MAP_desired_active_map_id",
                table: "ROBOT");

            migrationBuilder.DropForeignKey(
                name: "FK_ROBOT_MAP_reported_active_map_id",
                table: "ROBOT");

            migrationBuilder.DropTable(
                name: "AUDIT_LOG");

            migrationBuilder.DropTable(
                name: "AUTH_SESSION");

            migrationBuilder.DropTable(
                name: "BOOK_ISSUE_DETAIL");

            migrationBuilder.DropTable(
                name: "ENDPOINT_GROUP_MEMBER");

            migrationBuilder.DropTable(
                name: "FEEDBACK");

            migrationBuilder.DropTable(
                name: "INVENTORY_REPORT_DETAIL");

            migrationBuilder.DropTable(
                name: "JOB_EVENT");

            migrationBuilder.DropTable(
                name: "MOBILE_DEVICE");

            migrationBuilder.DropTable(
                name: "NOTIFICATION");

            migrationBuilder.DropTable(
                name: "PATROL_REPORT");

            migrationBuilder.DropTable(
                name: "ROBOT_CREDENTIAL");

            migrationBuilder.DropTable(
                name: "ROBOT_LOG");

            migrationBuilder.DropTable(
                name: "SCHEDULE");

            migrationBuilder.DropTable(
                name: "SHELF_ANCHOR");

            migrationBuilder.DropTable(
                name: "ZONE");

            migrationBuilder.DropTable(
                name: "BOOK_ISSUE");

            migrationBuilder.DropTable(
                name: "ENDPOINT_GROUP");

            migrationBuilder.DropTable(
                name: "BOOK_ITEM");

            migrationBuilder.DropTable(
                name: "INVENTORY_REPORT");

            migrationBuilder.DropTable(
                name: "JOB_STEP");

            migrationBuilder.DropTable(
                name: "ACCOUNT");

            migrationBuilder.DropTable(
                name: "ENDPOINT");

            migrationBuilder.DropTable(
                name: "BOOK");

            migrationBuilder.DropTable(
                name: "SHELF_LEVEL");

            migrationBuilder.DropTable(
                name: "JOB");

            migrationBuilder.DropTable(
                name: "WORKFLOW_STEP");

            migrationBuilder.DropTable(
                name: "BOOK_CATEGORY");

            migrationBuilder.DropTable(
                name: "SHELF");

            migrationBuilder.DropTable(
                name: "WORKFLOW");

            migrationBuilder.DropTable(
                name: "AISLE");

            migrationBuilder.DropTable(
                name: "FLOOR");

            migrationBuilder.DropTable(
                name: "MAP");

            migrationBuilder.DropTable(
                name: "ROBOT");

            migrationBuilder.DropTable(
                name: "ROBOT_MODEL");
        }
    }
}
