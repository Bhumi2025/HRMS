# HRMS Project Context

## Architecture Overview
- **Backend (`backend/Hrms.sln`):** ASP.NET Core (.NET 10) Clean Architecture:
  - `Hrms.Domain`: Entities, enums (`RoleCode`, `CompanyStatus`, `EmploymentStatus`, `AttendanceStatus`, etc.).
  - `Hrms.Application`: Services, DTOs, abstractions (`IUnitOfWork`, `ITenantContext`, `ITenantResolver`, `ICurrentUser`).
  - `Hrms.Infrastructure`: EF Core `MasterDbContext` (company registry) + per-tenant `HrmsDbContext` (isolated SQL Server database per company), repositories, JWT token service, SMTP email sender.
  - `Hrms.Api`: Controllers, `TenantResolutionMiddleware`, `PermissionAuthorizationFilter`, `ExceptionHandlingMiddleware`, `DatabaseBootstrap`.
  - `Hrms.Tests`: xUnit test suite (`backend/tests/Hrms.Tests`).
- **Frontend (`frontend/`):** Angular 21 standalone components, signals, `ApiService`, `SessionService`, `PermissionService`, `authInterceptor`.

## Multi-Tenancy & Security Boundaries
- Each tenant company has its own SQL Server database registered in `MasterDbContext.Companies`.
- `TenantResolutionMiddleware` resolves the tenant from JWT `companyId`/`companyCode` claims (or `X-Company-Code`/`X-Company-Id` headers for SuperAdmin) and rejects `Suspended` tenants.
- `PermissionAuthorizationFilter` enforces role-based module permissions (`COMP`, `EMPL`, `ATTD`, `LEAV`, `SHIF`, `PAYR`, `ONBD`, `SETT`, etc.) on the server.
- Never use or modify the live production database (`157.173.102.173`); local tests use InMemory/Fake providers or local SQL Server.

## Running & Verifying
- **Backend build:** `dotnet build backend/Hrms.sln --no-restore --disable-build-servers`
- **Backend tests:** `dotnet test backend/Hrms.sln --no-build --disable-build-servers`
- **Frontend dev build:** `npm --prefix frontend run build -- --configuration=development`
- **Bug tracker:** [docs/hrms-bugs.md](docs/hrms-bugs.md)
