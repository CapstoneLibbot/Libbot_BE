# Authentication and Authorization

LiBot uses JWT bearer authentication. Every API endpoint requires an authenticated user by default. `GET /api/health` and `POST /api/auth/login` are anonymous endpoints.

## Login APIs

### Login

```http
POST /api/auth/login
Content-Type: application/json

{
  "emailOrUsername": "librarian@example.com",
  "password": "your-password"
}
```

The `emailOrUsername` value can be the account email or username. The response contains an access token, a refresh token, and the authenticated user role.
Login returns `400` when the email format is invalid, `401` with a specific message when the account does not exist, the password is wrong, or the account is inactive, and `503`/`504` when the database is unavailable or times out.

### Refresh

```http
POST /api/auth/refresh
Content-Type: application/json

{
  "refreshToken": "<refresh-token>"
}
```

The API rotates the refresh token and returns a new access/refresh token pair. The old refresh token becomes invalid after a successful rotation. Refresh tokens are stored as SHA-256 hashes in `AUTH_SESSION` and expire after `Jwt__RefreshTokenExpirationDays`.

### Account creation

`POST /api/accounts` creates an account without a bearer token. The request role can be `Admin`, `Librarian`, `Reader`, or `Robot`. Other account management endpoints require the Admin role.

### Current user

```http
GET /api/auth/me
Authorization: Bearer <access-token>
```

The response contains the authenticated account's full profile. `PUT /api/auth/me`
updates only that account's email, full name, username, and phone; role and status
are preserved by the API.

### Logout

```http
POST /api/auth/logout
Authorization: Bearer <access-token>
```

JWT access tokens are not stored in the database. The API validates the signature, issuer, audience, and expiration on each request. The frontend refreshes the access token after a `401` and retries the failed request once. Logout revokes the refresh session; the current access token remains valid until it expires, so the client should remove both tokens.

### Account administration

Admin users can manage accounts through `GET /api/accounts`,
`GET/PUT /api/accounts/{id}`, and `DELETE /api/accounts/{id}`. Account responses never include password hashes.
The account list uses the same paginated response format as other list APIs:
`GET /api/accounts?page=1&pageSize=20&search=&role=&status=&sortBy=email&sortOrder=asc`.
The response contains `items`, `page`, `pageSize`, `totalCount`, `totalPages`, `sortBy`, and `sortOrder` inside `BaseResponse.data`.

## Roles

- `Admin`: full access to every protected policy.
- `Librarian`: library catalog, books, shelves, maps, workflows, jobs, loans, inventory and reader guidance.
- `Reader`: book and facility search, book details, guidance and feedback.
- `Robot`: robot telemetry, robot commands, inventory workflow callbacks and patrol workflow callbacks.

The account must exist in the `ACCOUNT` table, have an active status, contain a supported role, and contain a password hash created by ASP.NET Core `PasswordHasher<User>`. No plain-text password is accepted.

## Configuration

Set these values in the external environment, never in source control:

```dotenv
Jwt__Key=at-least-32-byte-random-secret
Jwt__Issuer=LiBot.Api
Jwt__Audience=LiBot.Clients
Jwt__ExpirationMinutes=60
Jwt__RefreshTokenExpirationDays=14
```

The key must be at least 32 bytes. Changing it invalidates existing tokens. The production container should receive the values through `/var/www/libbot-api/.env`.

For local development only, `Auth__DevelopmentBypass=true` enables a local
development identity for requests without a bearer token when the API runs with
`ASPNETCORE_ENVIRONMENT=Development`. Requests carrying a bearer token still use
JWT authentication and role policies. Any client that can reach this development
API without a bearer token can access its endpoints. Do not expose it to untrusted
networks or enable this setting in production.

## Protected API groups

`LibraryManagement` protects catalog administration, books, physical book items, categories, floors, aisles, shelves, endpoints, maps, zones, workflows, schedules, jobs, and book loans. `LibraryRead` protects reader book/facility search, details, guidance, feedback, and the read side of the book API. `Robot` protects robot telemetry and direct robot commands. `RobotOrLibrarian` protects inventory, patrol, and workflow data callbacks.
